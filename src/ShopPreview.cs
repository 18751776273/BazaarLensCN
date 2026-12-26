using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Cards.Encounter.Event;
using BazaarGameShared.Domain.Cards.Item;
using BazaarGameShared.Domain.Core;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Game;
using TheBazaar;
using TheBazaar.Tooltips;
using TheBazaar.UI;
using TheBazaar.UI.Tooltips;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace BazaarLensCN {
// The primary tooltip owns the inspection lifetime. Its secondary tooltip
// remains available for the native item preview, just like the monster board.
internal sealed class ShopPreview : IDisposable {
    // Tooltip_MonsterBoard_P uses ten sockets across a 2600-unit carpet.
    // Card gems have a fixed 50-unit height. Scale the entire board together.
    const float Pitch=260,Width=Pitch*ShopRows.Sockets,Height=484,CarpetHeight=512,RowStep=540;
    const float BarOffset=313,BarHeight=76,Extra=2*BarOffset+BarHeight-RowStep;
    static readonly Color gold=new Color32(249,210,133,255), mint=new Color32(136,227,210,255),
        cream=new Color32(250,234,202,255), rim=new Color32(165,120,62,255);
    sealed class Tile {
        public RectTransform rect,host;
        public AtlasCardSlot slot;
        public Guid id;
        public ETier tier;
        public CardTooltipData tip;
    }
    readonly List<Tile> tiles=new List<Tile>();
    List<List<AtlasCardPoolRow>> rows;
    int rowsPerPage;
    Texture carpetTexture;
    readonly List<RawImage> carpets=new List<RawImage>();
    ShopPool pagedPool;
    Tile active;
    Task showing;
    RectTransform root,panel,grid,highlight,header,foot,backs;
    Text subtitle,pages,oddsTitle;
    readonly Text[] oddsLabels=new Text[4];
    readonly List<Guid> skillIds=new List<Guid>();
    AtlasCardPool catalog;
    uint currentDay;
    Guid modeId;
    EHero currentHero;
    TieredSpawnProbabilities currentWeights;
    Font font;
    CardTooltipController owner;
    TCardEncounterEvent merchant;
    Task<AtlasCardPool> pending;
    ShopPool pool;
    int page;
    float nextScroll;
    bool failed;

    public void Tick(TooltipParentComponent parent,CardTooltipController ctrl,Action<Exception> warn){
        if(!parent || !ctrl || !ctrl.isActiveAndEnabled || !parent.IsCardTooltipControllerLocked(ctrl) ||
           !(ctrl.CurrentTooltipData is CardTooltipData tip) || !(tip.CardTemplate is TCardEncounterEvent shop) ||
           !ShopPool.Supports(shop) || Data.Run?.Player==null || Data.IsInCombat || Data.IsInPostCombat){
            if(owner || root || pending!=null || merchant!=null)Close();
            return;
        }
        if(owner!=ctrl || !ReferenceEquals(merchant,shop)){Close();owner=ctrl;merchant=shop;}
        if(failed)return;
        try{
            if(!root){
                var canvas=ctrl.RootCanvas as RectTransform;
                if(!canvas || !canvas.gameObject.activeInHierarchy)return;
                Create(canvas,tip,warn);
                pending=AtlasCardPool.CreateFromStaticDataAsync();
            }
            Fit();
            if(rowsPerPage==0)return;
            if(pending!=null){
                if(!pending.IsCompleted)return;
                catalog=pending.GetAwaiter().GetResult();
                pending=null;
            }
            var run=Data.Run;
            RefreshPool(run,Data.GetStatic()?.GetGameModeById(run.GameModeId));
            var mouse=Mouse.current;
            var keys=Keyboard.current;
            int step=0;
            if(mouse!=null && Time.unscaledTime>=nextScroll){
                float y=mouse.scroll.ReadValue().y;
                if(y!=0){step=y<0?1:-1;nextScroll=Time.unscaledTime+0.13f;}
            }
            if(keys!=null){
                if(keys.escapeKey.wasPressedThisFrame){Close();ctrl.Unlock();return;}
                if(keys.leftArrowKey.wasPressedThisFrame)step=-1;
                if(keys.rightArrowKey.wasPressedThisFrame)step=1;
            }
            if(step!=0 && page+step>=0 && page+step<PageCount)DrawPage(page+step);
            if(showing!=null && showing.IsCompleted){
                if(showing.IsFaulted)warn(showing.Exception.GetBaseException());
                showing=null;
            }
            if(mouse!=null)Hover(mouse.position.ReadValue(),parent);
        }catch(Exception e){
            ReleasePage();pending=null;failed=true;
            if(subtitle)subtitle.text="暂时无法读取候选物品";
            warn(e);
        }
    }
    // Cache only the catalog across changes. Labels, cards and hover data all
    // come from the same day and unlocked hero groups.
    void RefreshPool(BazaarGameClient.Domain.Models.Run run,TGameMode mode){
        TieredSpawnProbabilities weights=null;
        mode?.ItemSkillSpawnTierPercantagesByDay?.TryGetValue(run.Day,out weights);
        var skills=run.Player.Skills;
        bool same=pool!=null && currentDay==run.Day && modeId==run.GameModeId &&
            currentHero==run.Player.Hero && Equals(currentWeights,weights) && skills.Count==skillIds.Count;
        for(int i=0;same && i<skills.Count;i++)same=skills[i].TemplateId==skillIds[i];
        if(same)return;
        currentDay=run.Day;modeId=run.GameModeId;currentHero=run.Player.Hero;currentWeights=weights;
        skillIds.Clear();
        foreach(var skill in skills)skillIds.Add(skill.TemplateId);
        pool=new ShopPool(merchant,catalog,currentHero,new HashSet<Guid>(skillIds),weights);
        string name=Details.Clean(Details.Lookup(merchant.Id)??merchant.InternalName);
        oddsTitle.text=name+"   ·   第 "+currentDay+" 天   ·   品质概率";
        var best=pool.PreviewTier(ETier.Bronze);
        for(int i=0;i<oddsLabels.Length;i++){
            var tier=(ETier)i;
            string percent=pool.HasOdds?(pool.Probability(tier)*100).ToString("0.##",CultureInfo.InvariantCulture)+"%":"—";
            oddsLabels[i].text=Details.Tint(tier,TierName(tier)+"  "+percent);
            oddsLabels[i].fontStyle=best==tier?FontStyle.Bold:FontStyle.Normal;
        }
        string range=pool.FixedTier.HasValue ? "固定"+TierName(pool.FixedTier.Value) : "按最可能品质预览";
        subtitle.text=pool.HasOdds ? range+"   /   "+pool.Items.Count+" 件候选"+(pool.Partial?"（部分条件未知）":"") :
            "当天品质概率暂不可用";
        DrawPage(0);
    }
    static string TierName(ETier tier)=>tier==ETier.Bronze?"青铜":tier==ETier.Silver?"白银":
        tier==ETier.Gold?"黄金":tier==ETier.Diamond?"钻石":"传说";
    static RectTransform Box(Transform parent,string name,float x,float y,float w,float h,Color? color=null){
        var rect=(RectTransform)new GameObject(name,typeof(RectTransform)).transform;
        rect.gameObject.layer=parent.gameObject.layer;
        rect.SetParent(parent,false);
        rect.sizeDelta=new Vector2(w,h);
        rect.anchoredPosition=new Vector2(x,y);
        if(color.HasValue){
            var image=rect.gameObject.AddComponent<Image>();
            image.raycastTarget=false;image.color=color.Value;
        }
        return rect;
    }
    Text Label(RectTransform parent,string value,float x,float y,float width,int size,Color color,TextAnchor align=TextAnchor.MiddleCenter){
        var label=Box(parent,"Label",x,y,width,size+14).gameObject.AddComponent<Text>();
        label.raycastTarget=false;
        label.font=font;label.fontSize=size;label.color=color;label.alignment=align;
        label.resizeTextForBestFit=true;label.resizeTextMinSize=12;label.resizeTextMaxSize=size;
        label.horizontalOverflow=HorizontalWrapMode.Wrap;label.verticalOverflow=VerticalWrapMode.Truncate;
        label.text=value;
        return label;
    }
    async Task Carpet(RectTransform source,CardTooltipData tip,Action<Exception> warn){
        try{
            var encounter=Data.CardAndSkillLookup.GetCardController(tip.CardInstance) as EncounterController;
            var carpet=encounter?.CurrentEncounterDataObject?.encounterCarpet;
            if(!carpet)return;
            var texture=await carpet.LoadPortrait(true);
            if(source && source==root && texture){
                carpetTexture=texture;
                foreach(var surface in carpets){surface.texture=texture;surface.enabled=true;}
            }
        }catch(Exception e){warn(e);}
    }
    void Create(RectTransform canvas,CardTooltipData tip,Action<Exception> warn){
        if(!font)font=Font.CreateDynamicFontFromOSFont(new[]{"Microsoft YaHei UI","Microsoft YaHei","SimHei","Arial"},38);
        root=Box(canvas,"Lens · Merchant",0,0,0,0,new Color32(16,10,7,232));
        root.anchorMin=Vector2.zero;root.anchorMax=Vector2.one;
        root.gameObject.AddComponent<CanvasGroup>().blocksRaycasts=false;
        panel=Box(root,"Shop",0,0,Width,CarpetHeight);
        _=Carpet(root,tip,warn);
        header=Box(panel,"Tier odds",0,0,Width,BarHeight,new Color32(26,17,12,240));
        oddsTitle=Label(header,"正在读取品质概率…",-942,0,654,38,cream,TextAnchor.MiddleLeft);
        for(int i=0;i<oddsLabels.Length;i++){
            Box(header,"Divider",-600+i*475,0,2,38,rim);
            oddsLabels[i]=Label(header,"",-362+i*475,0,450,40,cream);
        }
        foot=Box(panel,"Controls",0,0,Width,BarHeight,new Color32(26,17,12,240));
        subtitle=Label(foot,"正在读取物品…",-797,0,944,37,gold,TextAnchor.MiddleLeft);
        Label(foot,"悬浮查看属性    ·    滚轮或 ← → 整页翻动    ·    右键关闭",145,0,1080,36,cream);
        pages=Label(foot,"",1026,0,484,38,mint,TextAnchor.MiddleRight);
        Fit();
    }
    static float RowY(int i,int count)=>((count-1)*.5f-i)*RowStep;
    void Fit(){
        Vector2 size=root.rect.size;
        float scale=Mathf.Min(size.x*.97f/Width,size.y*.25f/Height);
        if(scale<=0)return;
        if(panel.localScale.x!=scale){EndHover();panel.localScale=Vector3.one*scale;}
        int count=Mathf.Max(1,Mathf.FloorToInt((size.y*.98f/scale-Extra)/RowStep));
        if(count==rowsPerPage)return;
        int previousFirst=page*rowsPerPage;
        rowsPerPage=count;
        panel.sizeDelta=new Vector2(Width,count*RowStep+Extra);
        header.anchoredPosition=new Vector2(0,RowY(0,count)+BarOffset);
        foot.anchoredPosition=-header.anchoredPosition;
        if(pool!=null)DrawPage(previousFirst/count);
    }
    int PageCount=>Math.Max(1,(rows.Count+rowsPerPage-1)/rowsPerPage);
    void DrawPage(int number){
        if(!ReferenceEquals(pagedPool,pool)){
            rows=ShopRows.Pack(pool.Items);
            pagedPool=pool;
        }
        ReleasePage();
        page=Mathf.Clamp(number,0,PageCount-1);
        int first=page*rowsPerPage,end=Math.Min(first+rowsPerPage,rows.Count);
        float height=Height+(rowsPerPage-1)*RowStep;
        backs=Box(panel,"Boards",0,0,Width,height);
        grid=Box(panel,"Items",0,0,Width,height);
        pages.text=first==end?"":"第 "+(page+1)+" / "+PageCount+" 页";
        if(first==end){
            Label(grid,pool.HasOdds?"当前条件下没有可展示的物品":"暂无当天品质数据，无法确定物品池",0,0,1800,44,cream);
            return;
        }
        for(int i=first;i<end;i++)DrawRow(rows[i],RowY(i-first,rowsPerPage));
        highlight=Box(backs,"Hover",0,0,0,7,mint);
    }
    void DrawRow(List<AtlasCardPoolRow> items,float y){
        var board=Box(backs,"Trim",0,y,Width+8,CarpetHeight+6,rim);
        Box(board,"Leather",0,0,Width,CarpetHeight,new Color32(68,39,21,255));
        Box(board,"Inlay",0,0,Width-28,CarpetHeight-30,new Color32(47,28,17,255));
        var surface=Box(board,"Carpet",0,0,Width,CarpetHeight).gameObject.AddComponent<RawImage>();
        surface.raycastTarget=false;surface.texture=carpetTexture;surface.enabled=carpetTexture!=null;
        carpets.Add(surface);
        float left=-items.Sum(ShopRows.Units)*Pitch*.5f;
        foreach(var row in items){
            var tier=pool.PreviewTier(row.Tier).Value;
            float width=ShopRows.Units(row)*Pitch;
            var tile=new Tile{id=row.Id,tier=tier};
            tiles.Add(tile);
            tile.rect=Box(grid,"Item "+row.Name,left+width*.5f,y,width,Height);
            left+=width;
            tile.host=Box(tile.rect,"Card",0,0,width,Height);
            tile.slot=new AtlasCardSlot(tile.host);
            tile.slot.Show(row.Id,new TCardInstanceItem{TemplateId=row.Id,Tier=tier},false);
        }
    }
    // The slot may still be loading its image. Build a detached card from
    // cumulative tier attributes and let the game's secondary renderer show it.
    static CardTooltipData Describe(TCardItem template,ETier tier){
        var item=new ItemCard{InstanceId=new InstanceId(Guid.NewGuid().ToString()),TemplateId=template.Id,
            Template=template,Type=ECardType.Item,Size=template.Size,Tier=tier,Tags=template.Tags,
            HiddenTags=template.HiddenTags,Heroes=template.Heroes};
        foreach(var entry in template.Tiers.OrderBy(pair=>pair.Key)){
            if(entry.Key>tier)break;
            foreach(var attr in entry.Value.Attributes)item.Attributes[attr.Key]=attr.Value;
        }
        return new CardTooltipData(item,template);
    }
    void Hover(Vector2 point,TooltipParentComponent parent){
        Tile hit=null;
        foreach(var tile in tiles)
            if(RectTransformUtility.RectangleContainsScreenPoint(tile.rect,point,null)){hit=tile;break;}
        if(hit==active)return;
        EndHover();
        active=hit;
        if(hit==null)return;
        highlight.sizeDelta=new Vector2(hit.rect.rect.width-12,7);
        highlight.anchoredPosition=hit.rect.anchoredPosition+Vector2.down*248;
        if(hit.tip==null && Data.GetStatic()?.GetCardById(hit.id) is TCardItem template)
            hit.tip=Describe(template,hit.tier);
        if(hit.tip!=null){
            // DesktopTooltipPositioningStrategy applies the root canvas scale.
            float offset=(hit.rect.rect.width*.5f+4f)*panel.localScale.x;
            showing=parent.ShowSecondaryCardTooltipController(hit.rect,new Vector3(offset,0),hit.tip,true);
        }
    }
    void EndHover(){
        if(active!=null && highlight)highlight.sizeDelta=new Vector2(0,7);
        if(active?.tip!=null && Data.TooltipParentComponent)Data.TooltipParentComponent.HideSecondaryCardTooltipController();
        active=null;showing=null;
    }
    void ReleasePage(){
        EndHover();
        foreach(var tile in tiles)tile.slot?.Release();
        tiles.Clear();
        if(grid){grid.gameObject.SetActive(false);Object.Destroy(grid.gameObject);}
        if(backs){backs.gameObject.SetActive(false);Object.Destroy(backs.gameObject);}
        carpets.Clear();backs=highlight=grid=null;
    }
    public void Close(){
        ReleasePage();
        if(root){root.gameObject.SetActive(false);Object.Destroy(root.gameObject);}
        root=panel=header=foot=null;subtitle=pages=null;pool=pagedPool=null;rows=null;pending=null;owner=null;merchant=null;
        carpetTexture=null;page=rowsPerPage=0;
        oddsTitle=null;Array.Clear(oddsLabels,0,oddsLabels.Length);
        catalog=null;currentWeights=null;skillIds.Clear();
        failed=false;nextScroll=0;
    }
    public void Dispose(){Close();if(font)Object.Destroy(font);}
}
}
