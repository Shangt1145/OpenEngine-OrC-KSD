using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;

internal static class EffectCheck
{
    public static async Task Run()
    {
        using var feed=new OrcxMatchFeed(new OrcxMatchOptions
        {
            RuntimePackDir=OrcxV5ContentService.ResolveBasePackRoot(),
            PlayerDeckCardIds=Enumerable.Repeat("careless_talk",4)
                .Concat(Enumerable.Repeat("bloody_sickle",16)).ToArray(),
            OpponentDeckCardIds=Enumerable.Repeat("321st_rifle_regiment",20).ToArray(),
            ArtLookup=CardFaces.FindArt,
            OpponentStepSeconds=.01,
            Seed=1
        });
        var log=new System.Collections.Concurrent.ConcurrentQueue<OrcxCue>();
        feed.SequenceReady += sequence =>
        {
            foreach (var cue in sequence.Cues) log.Enqueue(cue);
        };
        await feed.StartAsync();
        var counter=feed.CurrentView!.SelfHand.First(c=>c.CardId=="careless_talk");
        await feed.SubmitAsync(new PlayCard(counter.Uid));
        if (feed.CurrentView!.SelfCounterCount!=1 || !log.Any(c=>c.Kind=="armed"))
            throw new InvalidOperationException("Counter arm failed");
        await feed.SubmitAsync(new PlayCard(counter.Uid));
        if (feed.CurrentView!.SelfCounterCount!=0 || feed.CurrentView.SelfKredits!=1)
            throw new InvalidOperationException("Counter refund failed");
        await feed.SubmitAsync(new PlayCard(counter.Uid));
        await feed.SubmitAsync(new EndTurn());
        for (int i=0;i<300 && feed.CurrentView!.Turn<3;i++)
        {
            feed.Advance(.05);
            await Task.Delay(20);
        }
        var cues=log.ToArray();
        int deploy=Array.FindIndex(cues,c=>c.Kind=="deploy" && c.Card?.OwnerSide=="enemy");
        int death=Array.FindIndex(cues,c=>c.Kind=="death");
        if (deploy<0 || death<=deploy || !cues.Any(c=>c.Kind=="countermeasure.triggered" && c.Card?.Uid==counter.Uid))
            throw new InvalidOperationException("Counter chain failed: "+string.Join(",",cues.Select(c=>c.Kind)));
        Console.WriteLine("PASS counter arm, refund and lethal AI deployment chain");

        var order=feed.CurrentView!.SelfHand.First(c=>c.CardId=="bloody_sickle");
        log.Clear();
        await feed.SubmitAsync(new PlayCard(order.Uid,TargetUid:feed.CurrentView!.EnemyLine.First().Uid));
        cues=log.ToArray();
        int reveal=Array.FindIndex(cues,c=>c.Kind=="order.played");
        int damage=Array.FindIndex(cues,c=>c.Kind=="damage");
        int draw=Array.FindIndex(cues,c=>c.Kind=="draw");
        if (reveal<0 || damage<=reveal || draw<=damage)
            throw new InvalidOperationException("Order chain failed: "+string.Join(",",cues.Select(c=>c.Kind)));
        Console.WriteLine("PASS order reveal, damage and draw sequence");
    }
}


