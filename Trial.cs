using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using System.Text.Json;

internal static class Trial
{
    static HashSet<string> Cards(string root)
    {
        using var json=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"data","cards.json")));
        return json.RootElement.EnumerateArray().Select(c=>c.GetProperty("id").GetString()!).ToHashSet();
    }

    internal static OrcxMatchOptions Options(OrcxTrialLaunchRequest request,OrcxV5ContentService content)
    {
        var ids=Cards(request.RuntimePackDir);
        foreach(var deck in new[]{request.PlayerDeckIds,request.OpponentDeckIds})
        {
            if(deck==null) continue;
            if(deck.Count<1) throw new InvalidDataException("当前对局至少需要一张牌。");
            foreach(var id in deck) if(!ids.Contains(id)) throw new InvalidDataException($"规则包缺少卡牌 {id}");
        }
        FaceAlbum.Bind(content);
        var art=content.BuildArtMap();
        return request.ToMatchOptions(id=>art.TryGetValue(id,out var file)?file:CardFaces.FindArt(id),
            seed:request.HeadlessVerify?61:Random.Shared.Next(1000000));
    }

    internal static async Task Verify(OrcxMatchOptions options,string baseRoot)
    {
        var custom=options.PlayerDeckCardIds!.Except(Cards(baseRoot)).ToHashSet();
        using var feed=new OrcxMatchFeed(options with {OpponentStepSeconds=.01});
        string? error=null, played=null;
        bool ai=false;
        feed.ErrorRaised+=e=>error=e;
        feed.TargetRequested+=(q,responder)=>responder.Complete(q.RequestId,q.Slots.ToDictionary(
            s=>s.Name,s=>(IReadOnlyList<string>)s.Allowed.Take(s.Max).Select(x=>x.Id).ToArray()));
        feed.SequenceReady+=seq=>{
            foreach(var c in seq.Cues)
            {
                if(c.Kind is "deploy" or "order.played" or "armed" && c.Card is {} card)
                {
                    if(card.OwnerSide=="enemy") ai=true;
                    else if(custom.Count==0 || custom.Contains(card.CardId)) played=card.CardId;
                }
                if(c.Kind is "attack" or "move" && seq.After.ActivePlayerSide=="enemy") ai=true;
            }
        };
        await feed.StartAsync();
        var faces=new CardFaces();
        for(int i=0;i<5000;i++)
        {
            if(error!=null) throw new Exception(error);
            if(feed.IsSubmitting){await Task.Delay(8);continue;}
            var v=feed.CurrentView!;
            if(ai && played!=null){Console.WriteLine($"TRIAL_SMOKE OK card={played} ai=1 turn={v.Turn}");return;}
            if(v.Phase=="over") break;
            if(v.ActivePlayerSide=="enemy"){feed.Advance(.2);await Task.Delay(8);continue;}
            var a=feed.CurrentActions;
            var next=v.SelfHand.FirstOrDefault(c=>!c.IsCounterArmed && a.PlayableUids.Contains(c.Uid)
                && (custom.Count==0 || custom.Contains(c.CardId)));
            if(next==null || played!=null) await feed.SubmitAsync(new EndTurn());
            else
            {
                faces.Get(next,true);
                await feed.SubmitAsync(new PlayCard(next.Uid,TargetUid:a.OrderTargets.FirstOrDefault(o=>o.Uid==next.Uid)?.TargetUids.FirstOrDefault()));
                if(feed.LastRejectionReason!=null) throw new Exception(feed.LastRejectionReason);
            }
        }
        throw new Exception($"试打未完成，玩家出牌 {played??"无"}，AI 行动 {ai}");
    }
}
