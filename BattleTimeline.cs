using System.Collections.Concurrent;
using System.Diagnostics;
using Kards.Ui.OrcxBridge;
using Orc.UI.Contracts;

internal sealed class BattleTimeline
{
    private readonly ConcurrentQueue<OrcxSequence> pending = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private OrcxSequence? playing;
    private int index;
    private int pairedUntil;
    private double due;
    private bool announced;
    public UiMatchView? View { get; private set; }
    private bool finishing;
    private bool opening;
    public bool Busy => opening || playing != null || !pending.IsEmpty || finishing && clock.Elapsed.TotalSeconds<due;
    public void Enqueue(OrcxSequence sequence) => pending.Enqueue(sequence);

    public void Tick(DeploymentBoard board)
    {
        if (clock.Elapsed.TotalSeconds < due) return;
        opening=false;
        if (playing != null && index == playing.Cues.Count)
        {
            View = playing.After;
            playing = null;
        }
        while (playing == null && pending.TryDequeue(out var next))
        {
            if(View==null && next.After.SelfHand.Count>0)
            {
                View=next.After;
                double deal=board.Deal(View.SelfHand);
                if(deal>0){opening=true;due=clock.Elapsed.TotalSeconds+deal;return;}
            }
            else if (View == null || next.Cues.Count == 0) View = next.After;
            else
            {
                playing = next;
                announced=false;
                index = pairedUntil = 0;

            }
        }
        if (View?.Phase=="over" && !finishing)
        {
            finishing=true;
            due=clock.Elapsed.TotalSeconds+DeploymentBoard.FinaleSeconds;
            return;
        }
        if (playing == null) return;
        if(pairedUntil>0)
        {
            // Both damage snapshots belong to one exchange. Keep armor/effect
            // messages and any subsequent deaths in the original signal order.
            if(index==pairedUntil-1) board.AcknowledgeReturn(playing.Cues[index++]);
            if(index>=playing.Cues.Count) { pairedUntil=0; return; }
            if(index>=pairedUntil) pairedUntil=0;
        }
        var cue = playing.Cues[index];
        if (cue.Kind=="declare")
        {
            index++;
            if (View?.ActivePlayerSide=="enemy")
                due=clock.Elapsed.TotalSeconds+board.PlayCue(cue with { Kind="intent.attack" },playing.After);
            return;
        }
        if (!announced && View?.ActivePlayerSide=="enemy" && cue.Kind is "move" or "deploy" &&
            (cue.Card==null || cue.Card.OwnerSide=="enemy"))
        {
            announced=true;
            due=clock.Elapsed.TotalSeconds+board.PlayCue(cue with { Kind="intent."+cue.Kind },playing.After);
            return;
        }
        announced=false;
        index++;
        double duration = board.PlayCue(cue, playing.After);
        if(pairedUntil!=0 && cue.Kind=="damage") duration=.055;
        // Only overlap an explicit reciprocal strike from THIS resolved action.
        // Ambush, triggered damage and death remain independent timeline entries.
        if(cue.Kind=="attack")
        {
            int j=index;
            while(j<playing.Cues.Count && playing.Cues[j].Kind is "armor" or "damage" &&
                  playing.Cues[j].Target==cue.Target) j++;
            if(j<playing.Cues.Count && playing.Cues[j] is {Kind:"retaliation"} counter &&
                counter.Source==cue.Target && counter.Target==cue.Source &&
                board.StartReturn(counter) is double overlap)
            {
                duration=overlap;
                pairedUntil=j+1;
            }
        }
        due = clock.Elapsed.TotalSeconds + duration;
    }
}
