using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using Orc.UI.Contracts;

internal static class MatchCheck
{
    public static async Task Run()
    {
        var deck=Enumerable.Repeat("12th_uan",40).ToArray();
        using var feed=new OrcxMatchFeed(new OrcxMatchOptions
        {
            RuntimePackDir=OrcxV5ContentService.ResolveBasePackRoot(),
            PlayerDeckCardIds=deck, OpponentDeckCardIds=deck, OpponentStepSeconds=.01
        });
        UiMatchView? before=null;
        int[] moves=new int[2], attacks=new int[2];
        int exchanges=0;
        var errors=new System.Collections.Concurrent.ConcurrentQueue<string>();
        feed.ErrorRaised += errors.Enqueue;
        feed.SequenceReady += sequence =>
        {
            var after=sequence.After;
            if (before!=null && before.Turn==after.Turn)
            {
                int side=before.ActivePlayerSide=="self" ? 0 : 1;
                int cost=0;
                foreach (var cue in sequence.Cues)
                {
                    if (cue.Kind=="move") moves[side]++;
                    else if (cue.Kind=="attack") attacks[side]++;
                    else continue;
                    var uid=cue.Kind=="move" ? cue.Target : cue.Source;
                    var unit=before.SelfLine.Concat(before.EnemyLine).Single(c=>c.Uid==uid);
                    cost+=unit.EffectiveOpCost ?? 0;
                }
                if (cost>0)
                {
                    int? oldPoints=side==0 ? before.SelfKredits : before.EnemyKredits;
                    int? newPoints=side==0 ? after.SelfKredits : after.EnemyKredits;
                    if (oldPoints-newPoints!=cost) errors.Enqueue($"Wrong operation cost for seat {side}");
                }
                if (sequence.Cues.FirstOrDefault(c=>c.Kind=="attack") is { } attack &&
                    sequence.Cues.Any(c=>c.Kind=="damage" && c.Source==attack.Target && c.Target==attack.Source))
                    exchanges++;
            }
            if (after.SelfLine.Any(c=>c.Zone=="frontline") && after.EnemyLine.Any(c=>c.Zone=="frontline"))
                errors.Enqueue("Both sides on frontline");
            before=after;
        };
        await feed.StartAsync();
        await feed.SubmitAsync(new PlayCard(feed.CurrentView!.SelfHand[0].Uid));
        var first=feed.CurrentView!.SelfLine.Single();
        await feed.SubmitAsync(new MoveUnit(first.Uid,"frontline"));
        if (feed.LastRejectionReason==null || feed.CurrentView.SelfLine.Single().Zone=="frontline"
            || feed.CurrentView.SelfKredits!=0)
            throw new InvalidOperationException("A unit moved without paying its operation cost");
        bool rangeChecked=false;
        for (int step=0;step<3500 && feed.CurrentView!.Phase!="over";step++)
        {
            if (errors.TryDequeue(out var error)) throw new InvalidOperationException(error);
            if (feed.IsSubmitting || feed.CurrentView.ActivePlayerSide=="enemy")
            {
                feed.Advance(.1);
                await Task.Delay(4);
                continue;
            }
            var view=feed.CurrentView;
            var actions=feed.CurrentActions;
            if (!rangeChecked && view.Turn>=3 && view.SelfLine.Any(c=>c.Zone=="support"))
            {
                var unit=view.SelfLine.First(c=>c.Zone=="support");
                await feed.SubmitAsync(new AttackUnit(unit.Uid,view.EnemyHq!.Uid));
                if (feed.LastRejectionReason?.Contains("前线目标")!=true || feed.CurrentView!.SelfKredits!=view.SelfKredits)
                    throw new InvalidOperationException("Out-of-range attack or rejected fee");
                rangeChecked=true;
                continue;
            }
            UiCommand command;
            if ((actions.AttackPreviews.FirstOrDefault(a=>a.DefenderUid==view.EnemyHq?.Uid)
                ?? actions.AttackPreviews.FirstOrDefault()) is { } attack)
                command=new AttackUnit(attack.AttackerUid,attack.DefenderUid);
            else if (actions.Moves.FirstOrDefault() is { } move) command=new MoveUnit(move.Uid,move.ToZone);
            else if (actions.PlayableUids.FirstOrDefault() is { } uid) command=new PlayCard(uid);
            else command=new EndTurn();
            await feed.SubmitAsync(command);
            if (feed.LastRejectionReason!=null) throw new InvalidOperationException(feed.LastRejectionReason);
        }
        var end=feed.CurrentView!;
        if (!rangeChecked || end.Phase!="over" || moves.Sum()==0 || attacks.Min()==0 || exchanges==0 || !errors.IsEmpty)
            throw new InvalidOperationException($"Incomplete match {end.Turn}: {end.Outcome}; moves {string.Join('/',moves)} attacks {string.Join('/',attacks)} exchanges {exchanges}; {string.Join(',',errors)}");
        Console.WriteLine($"PASS full match turn {end.Turn}: {end.Outcome}; moves {string.Join('/',moves)}, attacks {string.Join('/',attacks)}, retaliation exchanges {exchanges}");
    }
}

