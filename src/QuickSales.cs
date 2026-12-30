using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BazaarGameClient.Domain.Cards;
using BazaarGameClient.Domain.Models;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Core;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Effect;
using BazaarGameShared.Domain.Runs;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using HarmonyLib;
using TheBazaar;
using TheBazaar.Utilities;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace BazaarLensCN {
internal sealed class QuickSales : IDisposable {
    static readonly Guid machine=new Guid("16005305-bce3-4cae-8c90-8b6560def112");
    static readonly Guid chocolateBar=new Guid("1a3d4cde-333c-4936-b147-263d73f6d200");
    static readonly HashSet<Guid> islandFruit=new HashSet<Guid>{
        new Guid("9ad15f24-4def-4d82-8545-d73794cfbaf2"), // Coconut
        new Guid("deaad0b0-27bc-4800-928f-0fdf443d2c2d")  // Citrus
    };
    static readonly Guid spareChange=new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5");
    static readonly Guid goldChunk=new Guid("0c8298ad-3001-4631-9bed-df11a7425ced");
    static readonly Guid scrap=new Guid("6ba3778c-e760-44f3-b3b4-a4b4ca267cc2");
    static readonly Guid truffles=new Guid("2aab9e1b-8c8d-49d0-be45-5884731ebb08");
    static readonly HashSet<Guid> drinks=new HashSet<Guid>{
        new Guid("099cccf9-2372-4ebe-ac78-eee68f510979"),new Guid("4c8ea629-990e-4bdf-a7ef-a8520608e47b"),
        new Guid("411d0927-857b-468a-afa0-9d525a232922"),new Guid("199c5f39-cc7a-4ef1-ae55-b19d531e5e66"),
        new Guid("740c7183-d8aa-4bd5-b455-62c05309c60a"),new Guid("44ffc3d6-b696-4753-936b-6d590821de93"),
        new Guid("93857582-f36e-4833-82e3-c79d0fd19890")
    }; // Mystery Flavor is deliberately manual.
    static readonly HashSet<Guid> gums=new HashSet<Guid>{
        new Guid("73998555-1f68-440b-b28f-84c0f9f07579"),new Guid("acbddaec-41a7-452e-b4aa-357e75553d55"),
        new Guid("6d6199b4-82a4-441d-9329-f4164737ac6b"),new Guid("d0a15bf6-fc3a-47c5-84c5-7c34c6996598")
    };
    readonly Dictionary<InstanceId,float> retryAfter=new Dictionary<InstanceId,float>();
    Run trackedRun;
    float nextScan;
    static readonly MethodInfo pointAt=typeof(BoardManager).GetMethod("RaycastForComponent",
        BindingFlags.Instance|BindingFlags.NonPublic)?.MakeGenericMethod(typeof(ItemController));
    enum Step { Collect, AwaitPurchase, InStash }
    sealed class Order {
        public Run run=Data.Run;
        public InstanceId id;
        public Guid template;
        public Step step;
        public bool soda;
        public ETier? expectedTier;
        public EEnchantmentType? approved;
        public EContainerSocketId socket;
        public Task receipt;
        public float expires=Time.realtimeSinceStartup+15f;
    }
    sealed class Confirmation {
        public Order order;
        public ItemCard item;
        public EEnchantmentType enchantment;
        public ECardSize size;
        public ETier tier;
        public int? price;
        public string encounter=Data.CurrentState?.CurrentEncounterId;
        public RunState state=Data.CurrentState;
        public AppState app=AppState.CurrentState;
        public uint day=Data.Run.Day,hour=Data.Run.Hour;
        public float until=Time.realtimeSinceStartup+10f;
        public bool shown;
        public string text;
    }
    Confirmation prompt;
    public string Prompt=>prompt?.text;
    public void MarkShown(){if(prompt!=null)prompt.shown=true;}
    public void CancelPrompt()=>prompt=null;
    readonly List<Order> orders=new List<Order>();
    readonly Harmony hook=new Harmony("local.bazaar.lenscn.sales");
    static QuickSales active;
    readonly Func<bool> enabled,hotkey;
    readonly ConfigEntry<bool> soda;
    readonly Dictionary<Guid,(ConfigEntry<bool> option,string label)> automatic=new Dictionary<Guid,(ConfigEntry<bool>,string)>();
    readonly List<ConfigEntry<bool>> switches=new List<ConfigEntry<bool>>();
    readonly Action<string> log;
    readonly Action<Exception> warn;
    readonly PropertyInfo syncing;
    string notice;
    float until;
    public string Notice=>Time.realtimeSinceStartup<until?notice:null;
    void Notify(string text){notice=text;until=Time.realtimeSinceStartup+2.2f;log(text);}
    public QuickSales(Func<bool> enabled,Func<bool> hotkey,ConfigFile config,Action<string> log,Action<Exception> warn){
        this.enabled=enabled;this.hotkey=hotkey;this.log=log;this.warn=warn;
        ConfigEntry<bool> Register(string key,string label,string description,IEnumerable<Guid> ids,bool initial=true){
            var option=config.Bind("Sales",key,initial,description);
            switches.Add(option);
            foreach(var id in ids)automatic.Add(id,(option,label));
            return option;
        }
        soda=Register("AutoSellSoda","Soda","Sell owned sodas including enchanted ones, except Mystery Flavor",drinks);
        Register("AutoSellGumballs","Gumball","Sell colored gumballs including enchanted ones on the board and in the stash",gums);
        Register("AutoSellChocolateBars","Chocolate Bar","Sell Chocolate Bars including enchanted ones on the board and in the stash",new[]{chocolateBar});
        Register("AutoSellIslandFruit","Island fruit","Sell Coconut and Citrus, including enchanted ones",islandFruit);
        Register("AutoSellSpareChange","Spare Change","Sell only unenchanted Spare Change. Always keep enchanted copies.",new[]{spareChange});
        Register("AutoSellGoldChunk","Chunk of Gold","Sell Chunk of Gold including enchanted ones. Excludes Bar of Gold.",new[]{goldChunk});
        Register("AutoSellScrap","Scrap","Sell Scrap including enchanted ones. Buffs the leftmost Shield item.",new[]{scrap},false);
        Register("AutoSellTruffles","Truffles","Sell Truffles including enchanted ones. Buffs the leftmost item.",new[]{truffles},false);
        var handler=typeof(AppState).Assembly.GetType("TheBazaar.GameSimHandler",true);
        syncing=handler.GetProperty("IsHandlingRunSync")??throw new MissingMemberException("IsHandlingRunSync");
        HarmonyMethod Patch(string name)=>new HarmonyMethod(typeof(QuickSales),name);
        try{
            hook.Patch(AccessTools.Method(handler,"HandleMessage",new[]{typeof(NetMessageGameSim)}),
                Patch(nameof(Observe)),Patch(nameof(Receipt)));
            hook.Patch(AccessTools.Method(typeof(BoardManager),"TrySellItem",new[]{typeof(ItemController)}),
                prefix:Patch(nameof(Hotkey)));
            hook.Patch(AccessTools.Method(typeof(BoardManager),"OnCardStashedHandler",new[]{typeof(CardController),typeof(ItemController),typeof(bool)}),
                prefix:Patch(nameof(StashAnimation)));
            active=this;
        }catch{hook.UnpatchSelf();throw;}
    }
    static bool Ready(BoardManager board){
        var state=AppState.CurrentState;
        return board && state!=null && Data.Run?.Player!=null && !Data.IsInCombat && !state.IsReplayOrRecapActive()
            && !board.IsRecapViewOpen && board.AllowInteraction && state.CanHandleOperation(StateOps.SellItem)
            && !Data.CardRemoval.HasCardsPendingRemoval() && Data.IsStorageEnabled
            && Data.TooltipParentComponent && !Data.TooltipParentComponent.HasAnyLockedTooltipControllers();
    }
    static bool Current(ItemCard item)=>item!=null && item.Type==ECardType.Item && (int)item.Size>=1 && (int)item.Size<=3
        && !item.HiddenTags.Contains(EHiddenTag.Unsellable) && !string.IsNullOrEmpty(item.InstanceId.Value)
        && Data.Entities.TryGetValue(item.InstanceId,out var entity) && ReferenceEquals(entity,item);
    static bool Offered(ItemCard item)=>Current(item) && item.Owner==null && !item.Section.HasValue &&
        Data.CurrentState?.SelectionSet?.Contains(item.InstanceId.Value)==true;
    static bool Hotkey(BoardManager __instance,ItemController __0){
        var self=active;
        try{
            if(self==null || !self.enabled())return true;
            if(self.prompt!=null)return false;
            if(!self.hotkey() || !__0 || !(__0.CardData is ItemCard item) || item.Owner!=null)return true;
            if(Ready(__instance) && Offered(item))self.Collect(__0,item,null);
            return false;
        }catch(Exception e){self?.warn(e);return false;}
    }
    static bool Clickable(ItemController controller,ItemCard item)=>controller && controller.isActiveAndEnabled
        && ReferenceEquals(controller.CardData,item)
        && controller.CanBeClicked(new PointerEventData(EventSystem.current){button=PointerEventData.InputButton.Left});
    void Collect(ItemController controller,ItemCard item,Order queued){
        if(Clickable(controller,item))Purchase(item,queued);
    }
    static int? Price(ItemCard item){
        if(Data.CurrentState?.SelectionContextRules?.SelectionIsFree==true)return 0;
        return item.Attributes.TryGetValue(ECardAttributeType.BuyPrice,out int value)?value:(int?)null;
    }
    bool NeedsConfirmation(ItemCard item,Order order){
        // Owned consumables and the machine's free reward are intended for sale.
        // A manual purchase of an enchanted shop offer still requires Y.
        if((order.soda || order.step==Step.InStash) && AutoSaleKind(item)!=null)return false;
        if(!item.Enchantment.HasValue || order.approved==item.Enchantment)return false;
        var enchant=item.Enchantment.Value;
        var name=Details.Clean(Details.Lookup(item.TemplateId)??item.Template?.InternalName);
        string effect=Details.Clean(new LocalizableText(enchant.ToString()).GetLocalizedText());
        bool buy=order.step==Step.Collect;
        int? price=buy?Price(item):null;
        string action=buy?(price==0?"免费收取后出售？":price.HasValue?"花费 "+price+" 金币买入后出售？":"按当前价格买入后出售？")
            :"这件物品已在背包中，确认出售？";
        prompt=new Confirmation{order=order,item=item,enchantment=enchant,tier=item.Tier,size=item.Size,price=price,
            text=effect+" · "+name+"\n"+action};
        return true;
    }
    void CheckPrompt(BoardManager board){
        var keyboard=Keyboard.current;
        var mouse=Mouse.current;
        if(keyboard==null || keyboard.escapeKey.wasPressedThisFrame || keyboard.nKey.wasPressedThisFrame ||
            mouse?.leftButton.wasPressedThisFrame==true || mouse?.rightButton.wasPressedThisFrame==true || !Ready(board)){
            CancelPrompt();return;
        }
        ItemCard hovered=null;
        if(prompt.order.step==Step.Collect && !prompt.order.soda){
            var controller=pointAt?.Invoke(board,null) as ItemController;
            if(Clickable(controller,prompt.item))hovered=prompt.item;
        }
        Respond(hovered,keyboard.yKey.wasPressedThisFrame);
    }
    void Respond(ItemCard hovered,bool yes){
        var p=prompt;
        if(p==null)return;
        var item=p.item;var order=p.order;
        bool buy=order.step==Step.Collect;
        if(Time.realtimeSinceStartup>=p.until || order.run!=Data.Run || p.day!=Data.Run.Day || p.hour!=Data.Run.Hour ||
            p.app!=AppState.CurrentState || p.state!=Data.CurrentState || p.encounter!=Data.CurrentState?.CurrentEncounterId ||
            !enabled() || !(order.soda?soda.Value:hotkey()) || !Current(item) || order.id!=item.InstanceId ||
            item.TemplateId!=order.template || item.Size!=p.size || item.Tier!=p.tier || item.Enchantment!=p.enchantment ||
            (buy?(!Offered(item) || Price(item)!=p.price || (!order.soda && !ReferenceEquals(item,hovered)) ||
                    (order.soda && Data.CurrentState.SelectionSet.Count!=1)):!InStash(item,order.socket))){
            CancelPrompt();return;
        }
        if(!yes || !p.shown)return;
        CancelPrompt();
        order.approved=p.enchantment;
        if(buy)Purchase(item,order);
        else Sell(item,order);
    }
    void Purchase(ItemCard item,Order queued){
        var state=AppState.CurrentState;
        if(prompt!=null || !state.CanHandleOperation(StateOps.SelectItem) || !Offered(item)
            || orders.Any(o=>o.step==Step.AwaitPurchase || o.id==item.InstanceId))return;
        // HasSpaceFor counts all unlocked empty slots. The native purchase
        // command can repack a fragmented stash but falls back to the hand
        // when total capacity is insufficient.
        if(!(Data.Run.Player.Stash is CardContainer stash) || !stash.HasSpaceForCard(item)){
            Notify("背包空间不足，未收取");return;
        }
        if(item.CanFuse()){Notify("会触发合成，未收取");return;}
        if(queued?.soda==true && (!drinks.Contains(item.TemplateId) || Data.CurrentState.SelectionContextRules?.SelectionIsFree!=true))return;
        var order=queued??new Order{id=item.InstanceId,template=item.TemplateId,expectedTier=item.Tier};
        if(NeedsConfirmation(item,order))return;
        order.step=Step.AwaitPurchase;order.receipt=null;
        order.expires=Time.realtimeSinceStartup+12f;
        orders.Add(order);
        bool accepted=false;
        try{
            accepted=state.BuyItemCommand(item,EInventorySection.Stash,playMovement:false);
            if(accepted && item.LeftSocketId.HasValue)order.socket=item.LeftSocketId.Value;
        }
        finally{if(!accepted)orders.Remove(order);}
        if(accepted)log("Quick sale: awaiting stash confirmation.");
    }
    static void StashAnimation(ItemController __1,ref bool __2){
        if(active!=null && __1 && __1.CardData is ItemCard item &&
            active.orders.Any(o=>o.run==Data.Run && o.id==item.InstanceId && o.template==item.TemplateId))__2=false;
    }
    // Observe the game's normal update before it creates the new item. A local
    // optimistic change to Owner/Section alone never authorizes a sale.
    static void Observe(object __instance,NetMessageGameSim __0,out List<Order> __state){
        __state=null;
        var self=active;
        if(self==null)return;
        try{
            if(!self.enabled() || Data.Run?.Player==null || AppState.CurrentState is ReplayState ||
                (bool)self.syncing.GetValue(__instance)){self.Clear();return;}
            if(__0?.Data?.Events!=null)__state=self.ReadEvents(__0.Data);
        }catch(Exception e){self.Clear();self.warn(e);}
    }
    static void Receipt(List<Order> __state,Task __result){
        if(__state!=null)foreach(var order in __state)order.receipt=__result;
    }
    List<Order> ReadEvents(GameSim sim){
        var events=sim.Events;
        if(events.Any(e=>e is GameSimEventRunCompleted || e is GameSimEventPlayerInitialized)){Clear();return null;}
        var confirmed=new List<Order>();
        foreach(var e in events){
            if(e is GameSimEventCardDisposed gone)orders.RemoveAll(o=>o.id.Value==gone.InstanceId);
            if(e is GameSimEventCardMoved moved)orders.RemoveAll(o=>o.id.Value==moved.InstanceId);
            if(e is GameSimEventCardSold sold)orders.RemoveAll(o=>o.id.Value==sold.InstanceId);
            if(!(e is GameSimEventCardPurchased purchase))continue;
            var order=orders.Find(o=>o.step==Step.AwaitPurchase && o.id.Value==purchase.InstanceId);
            if(order==null)continue;
            if(order.run!=Data.Run || purchase.CombatantId!=ECombatantId.Player ||
                purchase.Section!=EInventorySection.Stash || purchase.LeftSocketId!=order.socket){
                orders.Remove(order);continue;
            }
            order.step=Step.InStash;
            confirmed.Add(order);
        }
        if(!soda.Value || !events.Any(e=>e is GameSimEventRunHourChanged) ||
            !events.Any(e=>e is GameSimEventCardDealt))return confirmed;
        var sources=Data.Entities.Values.OfType<ItemCard>().Where(x=>x.TemplateId==machine &&
            x.Owner==Data.Run.Player && x.Section.HasValue).ToDictionary(x=>x.InstanceId,x=>x.Tier);
        if(sources.Count==0)return confirmed;
        var effects=events.OfType<GameSimEventEffectExecuted>().Where(e=>e.ActionType==EActionCommandType.GameSpawnCards).ToList();
        bool fromMachine=effects.Any(e=>e.Source.HasValue && sources.ContainsKey(e.Source.Value));
        if(effects.Any(e=>!e.Source.HasValue || !sources.ContainsKey(e.Source.Value)))return confirmed;
        var generated=new List<Order>();
        foreach(var e in events){
            // Some rewards are presented on the top row. Never select a paid
            // offer or choose among alternatives on the player's behalf.
            if(e is GameSimEventCardDealt deal && deal.Type==ECardType.Item &&
                (fromMachine || sim.CurrentState?.StateName==ERunState.Loot) &&
                sim.CurrentState?.SelectionContextRules?.SelectionIsFree==true && sim.CurrentState.SelectionSet?.Count==1 &&
                sim.CurrentState.SelectionSet[0]==deal.InstanceId && Guid.TryParse(deal.TemplateId,out var offered) && drinks.Contains(offered))
                generated.Add(new Order{id=new InstanceId(deal.InstanceId),template=offered,step=Step.Collect,soda=true});
        }
        if(generated.Count>sources.Count || (!fromMachine && (sources.Count!=1 || generated.Count!=1)))return confirmed;
        foreach(var order in generated){
            if(string.IsNullOrEmpty(order.id.Value) || Data.Entities.ContainsKey(order.id) ||
                orders.Any(o=>o.id==order.id))continue;
            // Without an explicit source, only accept an unambiguous hourly
            // reward matching the machine's inherited tier.
            if(!fromMachine)order.expectedTier=sources.Values.Single();
            orders.Add(order);confirmed.Add(order);
            log("Soda Machine: new hourly drink queued.");
        }
        return confirmed;
    }
    static bool InStash(ItemCard item,EContainerSocketId socket)=>InInventory(item,EInventorySection.Stash,socket);
    static bool InInventory(ItemCard item,EInventorySection section,EContainerSocketId socket){
        var inventory=section==EInventorySection.Hand?Data.Run.Player.Hand:Data.Run.Player.Stash;
        var slots=(inventory as CardContainer)?.Container.Sockets;
        if(!Current(item) || item.Owner!=Data.Run.Player || item.Section!=section ||
            item.LeftSocketId!=socket || slots==null || (int)socket<0 || (int)socket+(int)item.Size>slots.Length)return false;
        for(int i=0;i<(int)item.Size;i++)if(!ReferenceEquals(slots[(int)socket+i],item))return false;
        return true;
    }
    void Sell(ItemCard item,Order order){
        if(!InStash(item,order.socket) || NeedsConfirmation(item,order))return;
        Submit(item,order.soda?"Soda":"Quick");
    }
    void Submit(ItemCard item,string kind){
        if(trackedRun!=Data.Run){retryAfter.Clear();trackedRun=Data.Run;}
        // Native success removes the entity immediately. On rollback the same
        // item returns, so re-check ownership and eligibility after a cooldown.
        if(AutoSaleKind(item)!=null)
            retryAfter[item.InstanceId]=Time.realtimeSinceStartup+5f;
        AppState.CurrentState.SellCardCommand(item);
        log(kind+" sale command issued.");
    }
    string AutoSaleKind(ItemCard item){
        // Red Envelope can generate valuable transform targets. Protect all
        // enchantments, including new ones, regardless of source or section.
        if(item.TemplateId==spareChange && item.Enchantment.HasValue)return null;
        return automatic.TryGetValue(item.TemplateId,out var rule) && rule.option.Value ? rule.label : null;
    }
    bool ScanSection(EInventorySection section){
        var inventory=section==EInventorySection.Hand?Data.Run.Player.Hand:Data.Run.Player.Stash;
        if(!(inventory is CardContainer bag))return false;
        var slots=bag.Container.Sockets;
        for(int i=0;i<slots.Length;i++){
            if(!(slots[i] is ItemCard item) || (trackedRun==Data.Run &&
                retryAfter.TryGetValue(item.InstanceId,out float retry) && Time.realtimeSinceStartup<retry))continue;
            var kind=AutoSaleKind(item);
            if(kind==null || !InInventory(item,section,(EContainerSocketId)i))continue;
            Submit(item,kind);
            return true;
        }
        return false;
    }
    void Scan(BoardManager board){
        if(orders.Count!=0 || prompt!=null || !enabled() || !Ready(board))return;
        if(!ScanSection(EInventorySection.Stash))ScanSection(EInventorySection.Hand);
    }
    public void Tick(){
        bool idle=orders.Count==0 && prompt==null;
        if(idle && (Time.realtimeSinceStartup<nextScan || !switches.Exists(option=>option.Value)))return;
        nextScan=Time.realtimeSinceStartup+0.35f;
        try{
            if(!enabled() || Data.Run?.Player==null || Data.IsInCombat || AppState.CurrentState is ReplayState){Clear();return;}
            var board=Singleton<BoardManager>.Instance;
            if(idle){Scan(board);return;}
            if(prompt!=null){CheckPrompt(board);return;}
            for(int i=0;i<orders.Count;){
                var order=orders[i];
                if(order.run!=Data.Run || Time.realtimeSinceStartup>=order.expires || !(order.soda?soda.Value:hotkey()) ||
                    order.receipt?.IsCanceled==true || order.receipt?.IsFaulted==true){
                    orders.RemoveAt(i);log("Quick sale canceled or expired.");continue;
                }
                if(order.step==Step.AwaitPurchase){
                    if(!(Data.GetCard(order.id.Value) is ItemCard waiting) || !InStash(waiting,order.socket)){
                        orders.RemoveAt(i);continue;
                    }
                    i++;continue;
                }
                if(order.receipt?.Status!=TaskStatus.RanToCompletion || !Ready(board)){i++;continue;}
                orders.RemoveAt(i);
                if(!Data.Entities.TryGetValue(order.id,out var entity) || !(entity is ItemCard item) ||
                    item.TemplateId!=order.template || item.InstanceId!=order.id ||
                    (order.expectedTier.HasValue && order.expectedTier.Value!=item.Tier))continue;
                if(order.step==Step.Collect){
                    if(Offered(item) && Data.CurrentState.SelectionSet.Count==1)
                        Collect(Data.CardAndSkillLookup.GetCardController(item) as ItemController,item,order);
                }else Sell(item,order);
                return;
            }
        }catch(Exception e){Clear();warn(e);}
    }
    public void Clear(){orders.Clear();notice=null;CancelPrompt();}
    public void Dispose(){active=null;Clear();hook.UnpatchSelf();}
}
}
