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
    private double due;
    private bool announced;
    public UiMatchView? View { get; private set; }
    public bool Busy => playing != null || !pending.IsEmpty;
    public void Enqueue(OrcxSequence sequence) => pending.Enqueue(sequence);

    public void Tick(DeploymentBoard board)
    {
        if (clock.Elapsed.TotalSeconds < due) return;
        if (playing != null && index == playing.Cues.Count)
        {
            View = playing.After;
            playing = null;
        }
        while (playing == null && pending.TryDequeue(out var next))
        {
            if (View == null || next.Cues.Count == 0) View = next.After;
            else
            {
                playing = next;
                announced=false;
                index = 0;

            }
        }
        if (playing == null) return;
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
        due = clock.Elapsed.TotalSeconds + duration;
    }
}
