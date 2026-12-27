using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using FMOD;
using FMOD.Studio;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;

namespace BazaarLensCN {
// Uses BazaarPlusPlus's public voice-lines.json v1 format. Data stays on disk.
internal sealed class VoiceSubtitles : IDisposable {
    sealed class Line {
        public string stem {get;set;}
        public string english {get;set;}
        public string chinese {get;set;}
        public float durationSeconds {get;set;}
    }
    sealed class Catalog {
        public int schemaVersion {get;set;}
        public Line[] lines {get;set;}
    }
    readonly Dictionary<string,Line> names=new Dictionary<string,Line>(StringComparer.OrdinalIgnoreCase);
    readonly Harmony patches=new Harmony("local.bazaar.lenscn.voice");
    static volatile VoiceSubtitles owner;
    // Keep both callbacks rooted even if a sound outlives the Unity component.
    static readonly EVENT_CALLBACK dialogue=OnDialogue, tutorial=OnTutorial;
    static EVENT_CALLBACK originalDialogue,originalTutorial;
    readonly object gate=new object();
    IntPtr handle;
    Line pending,current;
    float seconds,until;
    bool stopped;
    bool missed;
    readonly Action<string> log;
    GUIStyle cn,en;
    GUIContent chinese,english;
    public bool Visible=>current!=null;

    public VoiceSubtitles(string path,Action<string> log){
        this.log=log;
        if(!File.Exists(path)){log("Subtitles need BepInEx/config/BazaarLensCN/voice-lines.json");return;}
        if(new FileInfo(path).Length>8*1024*1024)throw new InvalidDataException("Subtitle file too large");
        var data=JsonConvert.DeserializeObject<Catalog>(File.ReadAllText(path),
            new JsonSerializerSettings {MaxDepth=8,TypeNameHandling=TypeNameHandling.None});
        if(data?.schemaVersion!=1 || data.lines==null)throw new InvalidDataException("Unsupported subtitles");
        foreach(var row in data.lines){
            if(row==null || string.IsNullOrWhiteSpace(row.stem) || string.IsNullOrWhiteSpace(row.chinese) ||
                string.IsNullOrWhiteSpace(row.english) || row.english.Length>512 || row.chinese.Length>256)continue;
            row.english=row.english.Trim();row.chinese=row.chinese.Trim();
            names[row.stem]=row;
        }
        int count=names.Count;
        if(count==0)throw new InvalidDataException("Empty subtitle catalog");
        // FMOD bank entries normally omit the numbered prefix used by the text catalog.
        foreach(var row in new List<Line>(names.Values)){
            int i=0;
            while(i<row.stem.Length && char.IsDigit(row.stem[i]))i++;
            if(i==0 || i>=row.stem.Length-1 || row.stem[i]!='_')continue;
            var alias=row.stem.Substring(i+1);
            if(!names.TryGetValue(alias,out var existing))names.Add(alias,row);
            else if(existing!=null && !alias.Equals(existing.stem,StringComparison.OrdinalIgnoreCase) &&
                !existing.english.Equals(row.english,StringComparison.OrdinalIgnoreCase))names[alias]=null;
        }
        try{
            var patch=new HarmonyMethod(typeof(VoiceSubtitles),nameof(ObserveRegistration));
            foreach(string method in new[]{"PlayVOInternal","PlayTutorialVO"})
                patches.Patch(AccessTools.Method(typeof(VOPlayer),method),transpiler:patch);
            owner=this;
            log("Bilingual subtitles ready: "+count+" lines.");
        }catch{patches.UnpatchSelf();throw;}
    }
    static IEnumerable<CodeInstruction> ObserveRegistration(IEnumerable<CodeInstruction> instructions,MethodBase original){
        var setter=AccessTools.Method(typeof(EventInstance),"setCallback",new[]{typeof(EVENT_CALLBACK),typeof(EVENT_CALLBACK_TYPE)});
        var code=new List<CodeInstruction>(instructions);
        // Leave the method alone if another plugin already rerouted the callback.
        int at=code.FindIndex(c=>c.Calls(setter));
        if(at<1 || !code[at-1].LoadsConstant((int)EVENT_CALLBACK_TYPE.STOPPED) ||
            code.FindLastIndex(c=>c.Calls(setter))!=at)throw new InvalidOperationException("Unexpected VO callback in "+original.Name);
        code[at].opcode=OpCodes.Call;
        code[at].operand=AccessTools.Method(typeof(VoiceSubtitles),
            original.Name=="PlayTutorialVO"?nameof(Tutorial):nameof(Dialogue));
        return code;
    }
    static RESULT Dialogue(ref EventInstance instance,EVENT_CALLBACK original,EVENT_CALLBACK_TYPE mask)=>
        Listen(ref instance,original,mask,ref originalDialogue,dialogue);
    static RESULT Tutorial(ref EventInstance instance,EVENT_CALLBACK original,EVENT_CALLBACK_TYPE mask)=>
        Listen(ref instance,original,mask,ref originalTutorial,tutorial);
    static RESULT Listen(ref EventInstance instance,EVENT_CALLBACK original,EVENT_CALLBACK_TYPE mask,
                         ref EVENT_CALLBACK saved,EVENT_CALLBACK listener){
        if(owner!=null && original!=null && mask==EVENT_CALLBACK_TYPE.STOPPED){
            var previous=Interlocked.CompareExchange(ref saved,original,null);
            if((previous==null || previous==original) &&
                instance.setCallback(listener,mask|EVENT_CALLBACK_TYPE.SOUND_PLAYED)==RESULT.OK)return RESULT.OK;
        }
        return instance.setCallback(original,mask);
    }
    static RESULT OnDialogue(EVENT_CALLBACK_TYPE type,IntPtr id,IntPtr arg)=>Receive(type,id,arg,originalDialogue);
    static RESULT OnTutorial(EVENT_CALLBACK_TYPE type,IntPtr id,IntPtr arg)=>Receive(type,id,arg,originalTutorial);
    static RESULT Receive(EVENT_CALLBACK_TYPE type,IntPtr id,IntPtr arg,EVENT_CALLBACK original){
        // The sound pointer is only valid in this callback. Never call Unity on the mixer thread.
        try{
            var captions=owner;
            if(captions!=null){
                if(type==EVENT_CALLBACK_TYPE.SOUND_PLAYED && arg!=IntPtr.Zero){
                    var sound=new Sound(arg);
                    if(sound.getName(out var name,512)==RESULT.OK){
                        float duration=sound.getLength(out uint ms,TIMEUNIT.MS)==RESULT.OK?ms*.001f:0f;
                        captions.Start(id,name,duration);
                    }
                }else if(type==EVENT_CALLBACK_TYPE.STOPPED)captions.Stop(id);
            }
        }catch{ /* Subtitle errors must not interfere with the game's release callback. */ }
        return type==EVENT_CALLBACK_TYPE.STOPPED?original(type,id,arg):RESULT.OK;
    }
    Line Find(string name){
        if(string.IsNullOrEmpty(name))return null;
        int start=Math.Max(name.LastIndexOf('/'),name.LastIndexOf('\\'))+1;
        int dot=name.LastIndexOf('.');
        string stem=dot>start?name.Substring(start,dot-start):name.Substring(start);
        names.TryGetValue(stem,out var line);
        return line;
    }
    void Start(IntPtr id,string name,float duration){
        var line=Find(name);
        lock(gate){
            if(line==null){missed=true;return;}
            pending=line;handle=id;stopped=false;
            seconds=duration>0 && duration<60 ? duration : line.durationSeconds;
        }
    }
    void Stop(IntPtr id){
        lock(gate){if(id==handle)stopped=true;}
    }
    bool reported,reportedMiss;
    public void Tick(bool enabled,float now){
        bool first=false,unknown=false;
        lock(gate){
            if(!enabled){pending=current=null;handle=IntPtr.Zero;stopped=false;return;}
            if(missed && !reportedMiss){reportedMiss=true;unknown=true;}
            if(pending!=null){
                current=pending;pending=null;
                until=now+(seconds>0 && seconds<60?seconds:4f)+.25f;
                first=!reported;reported=true;
                chinese=new GUIContent(current.chinese);
                english=new GUIContent(current.english);
            }
            if(stopped)until=Math.Min(until,now+.18f);
            if(now>=until)current=null;
        }
        if(unknown)log("Unmatched voice clip skipped.");
        if(first)log("First bilingual subtitle matched.");
    }
    public void Dispose(){
        if(owner==this){owner=null;patches.UnpatchSelf();}
    }
    Rect Layout(GUIStyle label,float scale,bool timed,bool notice,float width,float height,out float s,out float h1,out float h2){
        if(cn==null){
            cn=new GUIStyle(label){richText=false,alignment=TextAnchor.MiddleCenter,wordWrap=true};
            en=new GUIStyle(cn);
        }
        s=Mathf.Min(scale,width/880f,height/540f);
        cn.fontSize=Mathf.Max(14,Mathf.RoundToInt(26*s));
        en.fontSize=Mathf.Max(12,Mathf.RoundToInt(20*s));
        float maxWidth=Mathf.Min(width*.88f,1080*s);
        float w=Mathf.Min(maxWidth,Mathf.Ceil(Mathf.Max(cn.CalcSize(chinese).x,en.CalcSize(english).x))+12*s);
        h1=cn.CalcHeight(chinese,w)+2*s;
        h2=en.CalcHeight(english,w)+2*s;
        float bottom=height-Mathf.Max(height*.04f,timed?84*s:0);
        if(notice)bottom=Mathf.Min(bottom,height*.83f-16*s);
        return new Rect((width-w)*.5f-16*s,bottom-h1-h2-21*s,w+32*s,h1+h2+21*s);
    }
    public void Draw(GUIStyle label,float scale,bool timed,bool notice){
        if(!Visible)return;
        var rect=Layout(label,scale,timed,notice,Screen.width,Screen.height,out var s,out var h1,out var h2);
        float x=rect.x+16*s,y=rect.y+9*s,w=rect.width-32*s;
        GUI.color=new Color(.055f,.036f,.023f,.84f);
        GUI.DrawTexture(rect,Texture2D.whiteTexture);
        GUI.color=new Color(1f,.89f,.68f);
        GUI.Label(new Rect(x,y,w,h1),chinese,cn);
        GUI.color=new Color(.96f,.96f,.94f);
        GUI.Label(new Rect(x,y+h1+3*s,w,h2),english,en);
        GUI.color=Color.white;
    }
}
}
