using AnimeDesk;
using System.Text.Json;

internal static class MetadataExtras
{
    internal static void Run(string root,Action<bool,string> check)
    {
        static Season Local(params Episode[] episodes) =>
            new(){Series="夢旅",Name="夢旅",Episodes=[..episodes]};
        static Episode Video(string path,int number=1,string kind="正片") =>
            new(){Kind=kind,Number=number,Files=[new(){Path=path}]};
        var extras=new[]{"附加","NCOP","NCED","特典","MMR","OVA NCOP","OVA NCED"}
            .Select(kind=>Video(@"D:\动画\夢旅\EXTRA.mkv",1,kind)).ToArray();
        check(extras.All(ep=>!BgmMerge.BatchEligible(Local(ep))) &&
              !BgmMerge.BatchEligible(Local(extras)) && BgmMerge.Query(Local(extras))=="夢旅",
              "bonus-only imports excluded from batch, explicit matching retained");
        var menu=Video(@"D:\动画\夢旅\menu\[menu][01].mkv",99);
        var track=Video(@"D:\动画\夢旅\CDs\Track 01.mp3");
        check(!BgmMerge.BatchEligible(Local(menu,track)) && BgmMerge.BatchQuery(Local(menu,track))=="",
              "legacy disc menus and audio tracks never searched as episodes");
        var ova=Video(@"D:\动画\夢旅\OVA 01.mkv",1,"OVA");
        var separate=Local(ova);
        separate.BangumiId=42;
        check(BgmMerge.BatchEligible(separate) && BgmMerge.BatchQuery(separate)=="" &&
              BgmMerge.BatchEligible(BgmMerge.Wish(new(){Name="梦旅"})),
              "linked OVA and fileless wishlist entries preserved");
        var main=Video(@"D:\动画\夢旅\CD01\夢旅 - 01.mkv");
        var custom=Video(@"D:\动画\夢旅\夢旅 - 02.mkv",2);
        custom.Name="自定义标题";
        var pending=Video(@"D:\动画\夢旅\未分配.mkv");
        pending.Files[0].Pending=true;
        Episode[] others=[menu,track,ova,pending,..extras];
        var mixed=Local([main,custom,..others]);
        using var title=JsonDocument.Parse("""{"name":"夢旅","name_cn":"梦旅"}""");
        var snapshot=new BangumiSnapshot{Id=77,Original="夢旅",Name=title.RootElement.Title(),Total=2,
            Chapters=[new(1,1,"相遇","",""),new(2,2,"旅途","",""),new(99,99,"无关章节","","")]};
        check(BgmMerge.BatchEligible(mixed) && BgmMerge.Exact(mixed,[snapshot])==77,
              "bonus numbering does not block matching real episodes in CD01");
        BgmMerge.Apply(mixed,snapshot,root,true);
        check(mixed.Name=="梦旅" && mixed.Series=="夢旅" && main.Name=="相遇" && main.OnlineName=="相遇" &&
              custom.Name=="自定义标题" && others.All(ep=>ep.OnlineName=="" && ep.Name==""),
              "Chinese titles applied only to main episodes without manual overrides");
    }
}
