using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using HarmonyLib;
using TheBazaar;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BazaarLensCN {
internal sealed class CombatClock : IDisposable {
    const int FrameMs=50, Jump=3000/FrameMs;
    static readonly float[] rates={.5f,1f,1.5f,2f,3f};
    static CombatClock active;
    readonly Harmony hook=new Harmony("local.bazaar.lenscn.clock");
    readonly Func<bool> enabled;
    readonly Action<Exception> warn;
    readonly object signal;
    readonly MethodInfo remove, setSpeed;
    readonly PropertyInfo canReplay=AccessTools.Property(typeof(BoardRecapReplayButtonsController),"AllowInteraction");
    readonly Action<int> advance;
    object handler;
    AppState state;
    ReplayState replay;
    CombatSim sequence;
    Task playback;
    CancellationToken token;
    int frame=-1, last, target=-1, rate=1;
    bool paused, rewind, launching;
    float waitUntil;
    GUIStyle text;
    bool Current=>handler!=null && state==AppState.CurrentState && !token.IsCancellationRequested;
    bool Playing=>Current && playback?.IsCompleted!=true;
    bool Control=>Playing && replay!=null && replay.IsReplaying && enabled();
    internal bool Visible=>Current && enabled() && (rewind || (Playing && frame>=0));
    bool Waiting=>Control && paused && !rewind && target<0 && frame<last;

    internal CombatClock(Func<bool> enabled,Action<Exception> warn){
        this.enabled=enabled;this.warn=warn;
        var asm=typeof(Data).Assembly;
        var sim=asm.GetType("TheBazaar.CombatSimHandler",true);
        var start=AccessTools.Method(sim,"Simulate",new[]{typeof(NetMessageCombatSim),typeof(CancellationTokenSource)});
        setSpeed=AccessTools.Method(sim,"SetSpeed",new[]{typeof(float),typeof(bool)});
        var pause=AccessTools.Method(typeof(GameServiceManager),"GamePauseHandler",new[]{typeof(CancellationToken?)});
        if(start?.ReturnType!=typeof(Task) || pause?.ReturnType!=typeof(Task) || setSpeed==null)
            throw new MissingMethodException("Combat playback API");
        signal=asm.GetType("TheBazaar.Events",true).GetField("CombatSimFrameAdvanced").GetValue(null);
        advance=Advance;
        var add=AccessTools.Method(signal.GetType(),"AddListener",new[]{typeof(Action<int>),typeof(MonoBehaviour)});
        remove=AccessTools.Method(signal.GetType(),"RemoveListener",new[]{typeof(Action<int>)});
        if(add==null || remove==null)throw new MissingMethodException("Combat frame event");
        HarmonyMethod Patch(string name)=>new HarmonyMethod(typeof(CombatClock),name);
        try{
            add.Invoke(signal,new object[]{advance,null});
            hook.Patch(start,Patch(nameof(Before)),Patch(nameof(After)));
            hook.Patch(setSpeed,prefix:Patch(nameof(Speed)));
            hook.Patch(pause,postfix:Patch(nameof(Pause)));
            active=this;
        }catch{Dispose();throw;}
    }
    static void Before(object __instance,NetMessageCombatSim __0,CancellationTokenSource __1){
        var self=active;
        if(self==null)return;
        try{self.Start(__instance,__0?.Data,__1.Token);}
        catch(Exception e){self.Reset();self.warn(e);}
    }
    static void After(object __instance,Task __result){
        if(active!=null && active.handler==__instance)active.playback=__result;
    }
    void Start(object source,CombatSim sim,CancellationToken cancellation){
        var now=AppState.CurrentState;
        bool resume=rewind && replay==now && sequence==sim && enabled();
        if(!resume)Reset();
        if(!(sim?.Frames?.Count>0) || (!(now is CombatState) && !(now is ReplayState r && r.IsReplaying))){
            Reset();return;
        }
        handler=source;state=now;replay=now as ReplayState;sequence=sim;token=cancellation;
        frame=-1;last=sim.Frames.Count-1;playback=null;
        rewind=launching=false;waitUntil=0;
    }
    void Advance(int ms){
        // The first notification is the frame at t=0, including start-of-fight effects.
        if(!Playing || ms<=0)return;
        frame=Math.Min(last,frame+1);
        if(!rewind && frame>=target)target=-1;
    }
    static void Speed(object __instance,ref float __0){
        var c=active;
        if(c==null || c.handler!=__instance || !c.Control)return;
        __0=c.frame>=c.last?1f:(c.rewind || c.target>=0?8f:rates[c.rate]);
    }
    // Simulate stops its own stopwatch around this wait. Only extend the
    // replay's exact cancellation token, never a menu, live fight or final VFX.
    static void Pause(CancellationToken? __0,ref Task __result){
        var c=active;
        if(c!=null && __0.HasValue && __0.Value.CanBeCanceled && __0.Value==c.token && c.Waiting)
            __result=c.Hold(__result,__0.Value);
    }
    async Task Hold(Task native,CancellationToken key){
        await native;
        while(active==this && key==token && Waiting)await Task.Yield();
    }
    void Seek(int destination){
        if(!Control || rewind || frame>=last)return;
        destination=Mathf.Clamp(destination,0,last);
        if(destination==frame){target=-1;return;}
        target=destination;
        // Let the client finish its own playback, cleanup and card respawn.
        // Backward seeks use Replay() from the original snapshot, never inverse mutations.
        rewind=target<frame;
    }
    void Normal(){
        rate=1;paused=rewind=launching=false;target=-1;waitUntil=0;
    }
    internal void Reset(){
        var previous=handler;
        bool restore=previous!=null && replay!=null;
        handler=null;state=null;replay=null;sequence=null;token=default;playback=null;
        frame=-1;last=0;Normal();
        if(restore)try{setSpeed.Invoke(previous,new object[]{1f,false});}catch(Exception e){warn(e);}
    }
    void Restart(){
        if(playback.IsFaulted || playback.IsCanceled){Reset();return;}
        if(waitUntil==0)waitUntil=Time.realtimeSinceStartup+12;
        if(Time.realtimeSinceStartup>waitUntil){Reset();return;}
        if(launching || replay.IsReplaying || AppState.BlockInput || !Application.isFocused)return;
        var board=Singleton<BoardManager>.Instance;
        if(!board || board.StorageMoving || board.IsUpdatingBoard || board.IsRecapViewOpen ||
           board.SocketConnectionLost || Data.CardRemoval.HasCardsPendingRemoval())return;
        // Use the same button as a manual replay. Its own handler restores
        // the portrait, hides recap UI and performs the native board flip.
        var controls=board.RecapReplayButtons;
        if(!controls || canReplay?.GetValue(controls) is not true)return;
        var button=controls.ShownReplay;
        if(!button || !button.IsInteractable())return;
        launching=true;
        button.onClick.Invoke();
    }
    internal void Tick(float scale){
        if(handler==null)return;
        if(!Current){Reset();return;}
        if(!enabled()){if(Playing)Normal();else Reset();return;}
        if(playback?.IsCompleted==true){
            if(rewind)Restart();else Reset();
            return;
        }
        if(!Control || !Application.isFocused || rewind || frame<0 || frame>=last)return;
        var kb=Keyboard.current;
        if(kb!=null){
            if(kb.spaceKey.wasPressedThisFrame)paused=!paused;
            if(kb.upArrowKey.wasPressedThisFrame)rate=Math.Min(rate+1,rates.Length-1);
            if(kb.downArrowKey.wasPressedThisFrame)rate=Math.Max(rate-1,0);
            if(kb.leftArrowKey.wasPressedThisFrame)Seek(frame-Jump);
            else if(kb.rightArrowKey.wasPressedThisFrame)Seek(frame+Jump);
        }
        var mouse=Mouse.current;
        if(mouse==null || !mouse.leftButton.wasPressedThisFrame)return;
        var p=mouse.position.ReadValue();p.y=Screen.height-p.y;
        var rect=Panel(scale,true,out var s);
        if(!rect.Contains(p))return;
        Click((p-rect.position)/s);
    }
    void Click(Vector2 p){
        if(p.y>=37)Seek(Mathf.RoundToInt(Mathf.Clamp01((p.x-10)/400)*last));
        else if(p.x<64)Seek(frame-Jump);
        else if(p.x<132)paused=!paused;
        else if(p.x>=356)Seek(frame+Jump);
        else if(p.x>=288)rate=(rate+1)%rates.Length;
    }
    static Rect Panel(float scale,bool controls,out float s){
        float w=controls?420:104,h=controls?54:32;
        s=Mathf.Min(scale,(Screen.width-12)/w);
        return new Rect((Screen.width-w*s)*.5f,Screen.height-(h+7)*s,w*s,h*s);
    }
    static string Stamp(int f){
        int ms=Math.Max(0,f)*FrameMs;
        return $"{ms/60000}:{ms/1000%60:00}.{ms/10%100:00}";
    }
    internal void Draw(GUIStyle basis,float scale){
        bool controls=replay!=null;
        var panel=Panel(scale,controls,out var s);
        if(text==null)text=new GUIStyle(basis){alignment=TextAnchor.MiddleCenter,wordWrap=false};
        text.fontSize=Mathf.RoundToInt(16*s);
        void Paint(Rect r,Color color){GUI.color=color;GUI.DrawTexture(r,Texture2D.whiteTexture);}
        void Label(float x,float width,string value,Color color){
            GUI.color=color;
            GUI.Label(new Rect(panel.x+x*s,panel.y,width*s,(controls?37:32)*s),value,text);
        }
        var gold=new Color(1f,.83f,.47f);
        var mint=new Color(.45f,1f,.89f);
        Paint(panel,new Color(.085f,.052f,.034f,.93f));
        Paint(new Rect(panel.x,panel.y,panel.width,Mathf.Max(1,s)),gold);
        if(!controls){Label(0,104,Stamp(frame),gold);return;}
        if(rewind)Label(0,420,"正在重新播放至 "+Stamp(target),gold);
        else{
            foreach(float x in Dividers)
                Paint(new Rect(panel.x+x*s,panel.y+9*s,Mathf.Max(1,s),20*s),new Color(.49f,.38f,.23f));
            Label(0,64,"−3 秒",gold);
            Label(64,68,paused?"继续":"暂停",mint);
            Label(132,156,Stamp(frame)+" / "+Stamp(last),Color.white);
            Label(288,68,target>=0?"快进":rates[rate].ToString("0.#")+"×",mint);
            Label(356,64,"+3 秒",gold);
        }
        var track=new Rect(panel.x+10*s,panel.y+41*s,400*s,5*s);
        Paint(track,new Color(.37f,.29f,.22f));
        float Unit(int f)=>Mathf.Clamp01(f/(float)Math.Max(1,last));
        Paint(new Rect(track.x,track.y,track.width*Unit(rewind?0:frame),track.height),mint);
        Paint(new Rect(track.x+track.width*Unit(target>=0?target:frame)-2*s,track.y-3*s,4*s,11*s),gold);
    }
    static readonly float[] Dividers={64,132,288,356};
    public void Dispose(){
        if(active==this)active=null;
        Reset();
        try{remove.Invoke(signal,new object[]{advance});}catch(Exception e){warn(e);}
        hook.UnpatchSelf();
    }
}
}
