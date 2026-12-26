using System;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using TheBazaar;
using UnityEngine;

namespace BazaarLensCN {
internal sealed class ExpeditionTransition : IDisposable {
    static ExpeditionTransition active;
    readonly Harmony hook=new Harmony("local.bazaar.lenscn.expeditions");
    readonly Func<bool> enabled;
    readonly PropertyInfo transitioning;
    WeakReference expeditionBoard;
    Task pending;
    float started;
    string message;

    internal ExpeditionTransition(Func<bool> enabled){
        this.enabled=enabled;
        var controller=typeof(BoardStatePresentation).Assembly.GetType("TheBazaar.BoardTransitionController");
        var target=controller?.GetMethod("TransitionTo",BindingFlags.Instance|BindingFlags.NonPublic,
            null,new[]{typeof(string),typeof(string)},null);
        if(target?.ReturnType!=typeof(Task))throw new MissingMethodException("BoardTransitionController.TransitionTo");
        transitioning=controller.GetProperty("IsTransitioning");
        hook.Patch(target,new HarmonyMethod(typeof(ExpeditionTransition),nameof(Before)),
            new HarmonyMethod(typeof(ExpeditionTransition),nameof(After)));
        active=this;
    }
    static (string effect,string region) Expedition(string board){
        if(!Guid.TryParse(board,out var id))return default;
        switch(id.ToString("N")){
            case "3b249f86c639545b784d8c699cc6edd1":return ("BoardTransition_TinyWorld_Data_SO","微缩世界");
            case "90aba12db9903584fa42a1f9837ca8c3":return ("BoardTransition_TempleExpedition_Data_SO","神庙");
            case "015253f62ad7728478c6b3db0badc1bf":return ("BoardTransition_Default_Data_SO","坠落地点");
            default:return default;
        }
    }
    internal static string Entrance(string board,string presentation){
        if(string.IsNullOrEmpty(presentation))return null;
        var info=Expedition(board);
        if(presentation.EndsWith(".asset",StringComparison.OrdinalIgnoreCase))
            presentation=presentation.Substring(0,presentation.Length-6);
        return string.Equals(presentation,info.effect,StringComparison.OrdinalIgnoreCase)?"正在进入"+info.region+"…":null;
    }
    // CurrentBoardId has already been cleared when a return arrives. Remember
    // the controller that actually entered the expedition, including reconnects.
    string Transition(object controller,string board,string presentation){
        if(transitioning?.GetValue(controller) is true)return null;
        bool returning=ReferenceEquals(expeditionBoard?.Target,controller);
        expeditionBoard=Expedition(board).region!=null?new WeakReference(controller):null;
        if(!enabled() || string.IsNullOrEmpty(presentation))return null;
        if(returning && string.IsNullOrWhiteSpace(board))return "正在返回集市…";
        return Entrance(board,presentation);
    }
    // Keep the original Task, projectile wait and board loader. Null selects the
    // game's own path without a presentation prefab or either animation wait.
    static void Before(object __instance,string __0,ref string __1,out string __state){
        __state=active?.Transition(__instance,__0,__1);
        if(__state!=null)__1=null;
    }
    static void After(string __state,Task __result){
        if(active!=null && __state!=null && __result!=null && !__result.IsCompleted)
            active.Track(__result,__state,Time.realtimeSinceStartup);
    }
    internal void Track(Task task,string text,float now){
        pending=task;
        started=now;
        message=text;
    }
    internal string Loading(float now,out float elapsed){
        elapsed=now-started;
        if(pending==null)return null;
        // Never hide an error dialog indefinitely if a game task stalls.
        if(pending.IsCompleted || elapsed>=15f || !enabled()){Clear();return null;}
        return elapsed>=0.18f ? message : null;
    }
    internal void Clear(){pending=null;message=null;}
    public void Dispose(){
        active=null;
        Clear();
        hook.UnpatchSelf();
    }
}
}
