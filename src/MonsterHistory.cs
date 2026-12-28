using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BazaarGameClient.Domain.Models;
using BazaarGameShared.Domain.Cards.Encounter.Combat;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Runs;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BepInEx.Configuration;
using Newtonsoft.Json;
using TheBazaar;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BazaarLensCN {
internal sealed class MonsterHistory : IDisposable {
    internal sealed class Record {
        public int Picks, Wins, Losses;
        [JsonIgnore] internal int Total=>Wins+Losses;
        [JsonIgnore] internal int Band=>Total==0?0:2L*Wins<Total?1:5L*Wins<4L*Total?2:3;
        [JsonIgnore] internal string Percent=>Total==0?"—":(100L*Wins/Total)+"%";
    }
    readonly string path;
    readonly Func<bool> enabled;
    readonly ConfigEntry<bool> community;
    readonly Action<Exception> warn;
    readonly List<Action> remove=new List<Action>();
    readonly Dictionary<Guid,Record> records;
    readonly Record empty=new Record();
    CombatSim pending;
    Run run;
    Guid monster;
    WeakReference last;
    bool dirty;
    float retry;

    internal MonsterHistory(string path,Func<bool> enabled,ConfigEntry<bool> community,Action<Exception> warn){
        this.path=path;this.enabled=enabled;this.community=community;this.warn=warn;
        records=File.Exists(path)?JsonConvert.DeserializeObject<Dictionary<Guid,Record>>(File.ReadAllText(path)):
            new Dictionary<Guid,Record>();
        if(records==null)throw new InvalidDataException("Empty monster history");
        foreach(var row in records.Values)
            if(row==null || row.Wins<0 || row.Losses<0 || row.Picks<(long)row.Wins+row.Losses)
                throw new InvalidDataException("Invalid monster history");
        try{
            Listen("CombatSimReceived",(Action<CombatSim>)Begin);
            Listen("CombatEnded",(Action)Finish);
        }catch{Dispose();throw;}
    }
    void Listen(string name,Delegate callback){
        var type=typeof(Data).Assembly.GetType("TheBazaar.Events",true);
        var signal=type.GetField(name,BindingFlags.Static|BindingFlags.Public).GetValue(null);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var add=signal.GetType().GetMethod("AddListener",flags,null,new[]{callback.GetType(),typeof(MonoBehaviour)},null);
        var drop=signal.GetType().GetMethod("RemoveListener",flags,null,new[]{callback.GetType()},null);
        if(add==null||drop==null)throw new MissingMethodException(name);
        add.Invoke(signal,new object[]{callback,null});
        remove.Add(()=>drop.Invoke(signal,new object[]{callback}));
    }
    public void Dispose(){
        Clear();
        foreach(var drop in remove)try{drop();}catch(Exception ex){warn(ex);}
        remove.Clear();
        if(dirty)Flush();
    }
    internal void Clear(){pending=null;run=null;views.Clear();}
    void Begin(CombatSim sim){
        Clear();
        try{
            if(!enabled() || !(AppState.CurrentState is CombatState) || Data.Run?.Player==null ||
                Data.CurrentState?.StateName!=ERunState.Combat || !(sim?.Frames?.Count>0) || last?.Target==sim)return;
            if(!Guid.TryParse(Data.CurrentState.CurrentEncounterId,out var id))id=Data.CurrentEncounterId??Guid.Empty;
            if(id==Guid.Empty || !(Data.GetStatic()?.GetCardById(id) is TCardEncounterCombat encounter) ||
                !(encounter.CombatantType is TCombatantMonster target) || target.MonsterTemplateId==Guid.Empty)return;
            monster=target.MonsterTemplateId;
            pending=sim;run=Data.Run;
        }catch(Exception ex){warn(ex);}
    }
    void Finish(){
        var sim=pending;var current=run;
        pending=null;run=null;
        if(sim==null || !enabled() || current!=Data.Run || !(AppState.CurrentState is CombatState) ||
            Data.CurrentState?.StateName!=ERunState.Combat)return;
        last=new WeakReference(sim);
        if(!records.TryGetValue(monster,out var row))records.Add(monster,row=new Record());
        row.Picks++;
        if(!sim.IsDraw){
            if(sim.Winner==ECombatantId.Player)row.Wins++;
            else if(sim.Winner==ECombatantId.Opponent)row.Losses++;
        }
        Flush();
    }
    void Flush(){
        dirty=true;
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path+".tmp",JsonConvert.SerializeObject(records,Formatting.Indented));
            if(File.Exists(path))File.Replace(path+".tmp",path,path+".bak");
            else File.Move(path+".tmp",path);
            dirty=false;
        }catch(Exception ex){retry=Time.realtimeSinceStartup+30;warn(ex);}
    }

    struct View {
        internal EncounterController card;
        internal Record row;
        internal int rate;
        internal int Score(bool byRate)=>byRate?rate:row.Picks;
    }
    readonly List<View> views=new List<View>(3);
    float next;
    internal bool Visible=>views.Count!=0;
    static float Scale=>Mathf.Clamp(Mathf.Min(Screen.height/1080f,Screen.width/1920f),.72f,2.5f);
    static Rect Button(float s)=>new Rect(20*s,Screen.height*.32f,156*s,40*s);
    static Vector2 MousePoint(){
        var point=Mouse.current?.position.ReadValue()??Vector2.zero;
        return new Vector2(point.x,Screen.height-point.y);
    }
    internal void Tick(bool blocked){
        float now=Time.realtimeSinceStartup;
        if(dirty && now>=retry)Flush();
        if(blocked || !enabled() || Data.Run?.Player==null || Data.IsInCombat || Data.IsInPostCombat ||
            Data.IsStorageOpen || CardController.IsAnyCardDragging || AppState.CurrentState is ReplayState ||
            (Data.TooltipParentComponent && Data.TooltipParentComponent.HasAnyLockedTooltipControllers())){
            views.Clear();next=0;return;
        }
        if(now>=next){
            next=now+.15f;
            views.Clear();
            if(Data.CardAndSkillLookup==null)return;
            foreach(var obj in Data.CardAndSkillLookup.CardControllerDictionary.Values){
                if(!(obj is EncounterController card) || !card || !card.isActiveAndEnabled ||
                    !card.IsSelectableEncounter || card.IsHeroPortrait || card.CardData?.Type!=ECardType.CombatEncounter ||
                    !(card.CardData.Template is TCardEncounterCombat encounter) ||
                    !(encounter.CombatantType is TCombatantMonster target))continue;
                var id=target.MonsterTemplateId;
                views.Add(new View{card=card,row=records.TryGetValue(id,out var row)?row:empty,rate=MonsterPicks.Rate(id)});
            }
        }
        if(Visible && !AppState.BlockInput && Toggle(Keyboard.current?.f7Key.wasPressedThisFrame==true,
            Mouse.current?.leftButton.wasPressedThisFrame==true,MousePoint(),Scale))community.Value=!community.Value;
    }
    static bool Toggle(bool key,bool clicked,Vector2 pointer,float scale){
        return key || (clicked && Button(scale).Contains(pointer));
    }
    static Vector2 Top(Camera cam,EncounterController card){
        Bounds b;
        if(card.BoxCollider && card.BoxCollider.enabled && card.BoxCollider.bounds.size.sqrMagnitude>.0001f)
            b=card.BoxCollider.bounds;
        else{
            var p=cam.WorldToScreenPoint(card.transform.position);
            return new Vector2(p.x,Screen.height*.89f-p.y);
        }
        float y=0;
        for(int i=0;i<8;i++){
            var corner=new Vector3((i&1)==0?b.min.x:b.max.x,(i&2)==0?b.min.y:b.max.y,(i&4)==0?b.min.z:b.max.z);
            y=Mathf.Max(y,cam.WorldToScreenPoint(corner).y);
        }
        return new Vector2(cam.WorldToScreenPoint(b.center).x,Screen.height-y);
    }
    static Rect Badge(Vector2 top,float s,int width,int height){
        float w=182*s,h=34*s,y=top.y-46*s-h;
        if(y<3)y=Mathf.Max(top.y+9*s,46*s);
        return new Rect(Mathf.Clamp(top.x-w*.5f,2,width-w-2),Mathf.Min(y,height-h-2),w,h);
    }
    static readonly Color[] colors={new Color(.69f,.72f,.76f),new Color(1,.31f,.26f),
        new Color(1,.82f,.18f),new Color(.24f,.94f,.52f)};
    static readonly Color gold=new Color(1,.80f,.36f),dark=new Color(.09f,.055f,.035f,.94f);
    GUIStyle style;
    static void Fill(Rect r,Color c){GUI.color=c;GUI.DrawTexture(r,Texture2D.whiteTexture);}
    void Text(Rect r,string text,Color c){GUI.color=c;GUI.Label(r,text,style);}
    static bool Leader(int score,int best,int known)=>known>=2 && best>0 && score==best;
    internal void Draw(GUIStyle label,bool caption){
        var cam=Camera.main;
        if(!cam || !Visible)return;
        if(style==null)style=new GUIStyle(label){alignment=TextAnchor.MiddleCenter,wordWrap=false,fontStyle=FontStyle.Bold};
        float s=Scale;
        style.fontSize=Mathf.RoundToInt(18*s);
        bool byRate=community.Value;
        var button=Button(s);
        var pointer=MousePoint();
        Fill(button,dark);
        Fill(new Rect(button.x,button.y,button.width,2*s),gold);
        Text(button,byRate?"社区选择  ·  F7":"个人选择  ·  F7",gold);
        int best=0,known=0;
        string help=null;
        if(button.Contains(pointer))help="点击切换箭头依据\n个人次数 / 社区选择率\n颜色始终是个人胜率\n<color=#ff6556>低于 50%</color>   <color=#ffdc42>50–79%</color>\n<color=#53ed8c>至少 80%</color>   灰色待统计";
        foreach(var v in views){
            int score=v.Score(byRate);
            if(score>=0){known++;best=Math.Max(best,score);}
        }
        foreach(var v in views){
            if(!v.card || !v.card.isActiveAndEnabled || !v.card.IsSelectableEncounter)continue;
            var top=Top(cam,v.card);
            if(top.x<=0 || top.x>=Screen.width || top.y<0 || top.y>=Screen.height)continue;
            var rect=Badge(top,s,Screen.width,Screen.height);
            if(caption && rect.y<Screen.height*.17f)rect.y=Mathf.Max(top.y+9*s,46*s);
            var color=colors[v.row.Band];
            Fill(rect,dark);
            Fill(new Rect(rect.x,rect.y,7*s,rect.height),color);
            string rate=v.rate<0?"—":v.rate+"%";
            Text(new Rect(rect.x+7*s,rect.y,78*s,rect.height),"选"+(byRate?rate:v.row.Picks.ToString()),Color.white);
            Text(new Rect(rect.x+84*s,rect.y,76*s,rect.height),"胜"+v.row.Percent,color);
            if(Leader(v.Score(byRate),best,known)){
                float x=rect.xMax-13*s,y=rect.y+6*s;
                Fill(new Rect(x-3*s,y,6*s,13*s),gold);
                for(int i=0;i<9;i++)Fill(new Rect(x-(9-i)*s,y+(12+i)*s,(18-2*i)*s,1.1f*s),gold);
            }
            if(rect.Contains(pointer))help=$"个人选 {v.row.Picks} 次\n{v.row.Wins} 胜  {v.row.Losses} 负\n社区选择率 {rate}";
        }
        if(help!=null){
            var info=new Rect(button.x,button.yMax+3*s,208*s,button.Contains(pointer)?146*s:92*s);
            Fill(info,dark);Text(info,help,Color.white);
        }
        GUI.color=Color.white;
    }
}
}
