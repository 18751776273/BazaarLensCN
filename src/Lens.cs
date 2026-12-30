using BepInEx;
using BepInEx.Configuration;
using System;
using System.Reflection;
using System.Collections.Generic;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Cards.Item;
using BazaarGameShared.Domain.Core.Types;
using TheBazaar;
using TheBazaar.Tooltips;
using TheBazaar.UI.Tooltips;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BazaarLensCN {
[BepInPlugin("local.bazaar.lenscn","Bazaar Lens CN","0.7.2")]
[DefaultExecutionOrder(1000)]
[BepInProcess("TheBazaar.exe")]
public sealed class Lens : BaseUnityPlugin {
    static readonly FieldInfo primary=typeof(TooltipParentComponent).GetField("_cardTooltipController",BindingFlags.NonPublic|BindingFlags.Instance);
    ConfigEntry<bool> compare,monsters;
    ConfigEntry<float> scale;
    readonly HashSet<string> logged=new HashSet<string>();
    CardTooltipData current;
    CardTooltipController view;
    ETier tier;
    EEnchantmentType? enchantment;
    EnchantOffers offers;
    bool preview,reportedPreview;
    readonly TooltipLayout layout=new TooltipLayout();
    readonly ShopPreview shop=new ShopPreview();
    string title="", body="";
    bool show=true,reportedHover,reportedDraw,reportedNative;
    readonly NativeTiers inline=new NativeTiers();
    GUIStyle label,loadingLabel;
    ExpeditionTransition expeditions;
    QuickSales sales;
    CombatClock clock;
    VoiceSubtitles subtitles;
    MonsterHistory history;
    float UiScale=>Mathf.Clamp(Screen.height/1080f,0.8f,2.5f)*Mathf.Clamp(scale.Value,0.7f,1.6f);
    Font font;
    readonly Vector3[] corners=new Vector3[4];
    void Awake(){
        compare=Config.Bind("Info","Compare",true,"Compare item and skill tiers");
        monsters=Config.Bind("Info","Monsters",true,"Visible encounter loadout");
        scale=Config.Bind("Info","Scale",1f,"Overlay scale 0.7 to 1.6");
        if(primary==null){Logger.LogError("Unsupported tooltip API. Overlay disabled.");enabled=false;return;}
        var fast=Config.Bind("Info","FastExpeditions",true,"Skip expedition entry and exit cutscenes");
        try{
            expeditions=new ExpeditionTransition(()=>show && fast.Value && isActiveAndEnabled);
            Logger.LogInfo("Expedition entry and exit hook ready.");
        }catch(Exception e){Logger.LogWarning("Expedition skip unavailable: "+e);}
        var legacy=Config.Bind("Sales","GumballHotkey",true,"Initial value for QuickSellHotkey on upgrade");
        var quick=Config.Bind("Sales","QuickSellHotkey",legacy.Value,"Buy the hovered item into the stash and sell it. Enchanted items require Y.");
        try{
            sales=new QuickSales(()=>show && isActiveAndEnabled,()=>quick.Value,Config,
                text=>Logger.LogInfo(text),Warn);
            Logger.LogInfo("Quick sales ready.");
        }catch(Exception e){Logger.LogWarning("Quick sales unavailable: "+e);}
        var timer=Config.Bind("Info","CombatClock",true,"Show combat time and controls for native replays");
        try{
            clock=new CombatClock(()=>show && timer.Value && isActiveAndEnabled,Warn);
            Logger.LogInfo("Combat clock and replay controls ready.");
        }catch(Exception e){Logger.LogWarning("Combat clock unavailable: "+e);}
        if(Config.Bind("Info","VoiceSubtitles",true,"Show Chinese and English captions for spoken dialogue").Value){
            try{
                subtitles=new VoiceSubtitles(System.IO.Path.Combine(Paths.ConfigPath,"BazaarLensCN","voice-lines.json"),
                    text=>Logger.LogInfo(text));
            }catch(Exception e){Logger.LogWarning("Subtitles unavailable: "+e);}
        }
        var track=Config.Bind("Info","MonsterHistory",true,"Record completed monster fights locally and show history");
        var community=Config.Bind("Info","CommunityPicks",false,"Rank monster choices by community pick rate (F7)");
        try{
            history=new MonsterHistory(System.IO.Path.Combine(Paths.ConfigPath,"BazaarLensCN","monster-history.json"),
                ()=>show && track.Value && isActiveAndEnabled,community,Warn);
            Logger.LogInfo("Monster history ready.");
        }catch(Exception e){Logger.LogWarning("Monster history unavailable: "+e);}
        Logger.LogInfo("Lens ready. F8 toggles display. Alt toggles enchantment previews.");
    }
    void Warn(Exception e){
        string key=e.GetType().Name+":"+e.TargetSite?.Name;
        if(logged.Count<8 && logged.Add(key)) Logger.LogWarning(key+" "+e.Message);
    }
    void Clear(){
        inline.Restore();
        layout.Clear();
        current=null;view=null;body=title="";
    }
    void OnApplicationFocus(bool focused){if(!focused)sales?.CancelPrompt();}
    void OnDisable(){history?.Clear();subtitles?.Tick(false,0);clock?.Reset();sales?.Clear();expeditions?.Clear();shop.Close();Clear();}
    void OnDestroy(){history?.Dispose();subtitles?.Dispose();clock?.Dispose();sales?.Dispose();expeditions?.Dispose();shop.Dispose();layout.Dispose();if(font) Destroy(font);}
    // The game's IsCardTooltipDisplayed compares a tooltip to its sequence
    // component. Even on the same GameObject those are distinct Unity objects.
    internal static CardTooltipData ReadHover(TooltipParentComponent parent,out CardTooltipController ctrl){
        ctrl=null;
        if(!parent || TooltipParentComponent.CardTooltipsBlocked) return null;
        ctrl=primary.GetValue(parent) as CardTooltipController;
        if(!ctrl || !ctrl.gameObject.activeInHierarchy || parent.IsCardTooltipControllerLocked(ctrl))return null;
        var group=ctrl.PositioningCanvasGroup;
        if(group && group.alpha<=0f)return null;
        var tip=ctrl.CurrentTooltipData as CardTooltipData;
        return tip?.CardInstance!=null && tip.CardTemplate!=null ? tip : null;
    }
    internal void TogglePreview(){
        preview=!preview;
        Clear();
        Logger.LogInfo("Enchantment preview "+(preview?"on":"off"));
    }
    void LateUpdate(){
        try {
            var keyboard=Keyboard.current;
            if(keyboard!=null && keyboard.f8Key.wasPressedThisFrame){
                show=!show;
                if(!show){history?.Clear();expeditions?.Clear();sales?.Clear();}
                Logger.LogInfo("Overlay "+(show?"on":"off"));
            }
            subtitles?.Tick(show && Application.isFocused,Time.realtimeSinceStartup);
            try{clock?.Tick(UiScale);}catch(Exception e){clock?.Reset();Warn(e);}
            if(!show||!Application.isFocused){shop.Close();Clear();return;}
            try{history?.Tick(sales?.Prompt!=null);}catch(Exception e){history?.Clear();Warn(e);}
            sales?.Tick();
            var parent=Data.TooltipParentComponent;
            shop.Tick(parent,parent ? primary.GetValue(parent) as CardTooltipController : null,Warn);
            if(keyboard!=null && (keyboard.leftAltKey.wasPressedThisFrame || keyboard.rightAltKey.wasPressedThisFrame))
                TogglePreview();
            var tip=ReadHover(Data.TooltipParentComponent,out var ctrl);
            if(tip==null){Clear();return;}
            var card=tip.CardInstance;
            var item=card as ItemCard;
            var available=preview && item!=null ? EnchantOffers.Read() : default;
            if(tip!=current || ctrl!=view || tier!=card.Tier || enchantment!=item?.Enchantment || !offers.Same(available) || inline.Changed(card)){
                Clear();current=tip;view=ctrl;tier=card.Tier;enchantment=item?.Enchantment;
                offers=available;
                if(!reportedHover){reportedHover=true;Logger.LogInfo("First visible card tooltip: "+card.Type);}
                if(card.Type==ECardType.Item || card.Type==ECardType.Skill){
                    try{inline.Prepare(ctrl,tip,compare.Value);}catch(Exception e){Warn(e);}
                    if(preview && item!=null && tip.CardTemplate is TCardItem template){
                        try{
                            var lines=Enchants.Build(item,template,Warn,offers);
                            if(lines.Length>0 && layout.Show(ctrl,lines) && !reportedPreview){
                                reportedPreview=true;Logger.LogInfo("Enchantment preview attached");
                            }
                        }catch(Exception e){Warn(e);}
                    }
                }else if(monsters.Value && tip.Monster!=null && !Data.IsInCombat && !Data.IsInPostCombat){
                    try{title=Details.Clean(tip.GetTitle());}
                    catch(Exception e){Warn(e);title=Details.Clean(tip.CardTemplate.InternalName);}
                    body=Details.Monster(tip.Monster,Details.Lookup);
                }
            }
            if(inline.Refresh()){
                layout.Dirty(ctrl);
                if(!reportedNative){reportedNative=true;Logger.LogInfo("Native tier values applied");}
            }
            layout.Update();
        }catch(Exception e){Warn(e);Clear();}
    }
    static void Fill(Rect rect,Color color){
        GUI.color=color;
        GUI.DrawTexture(rect,Texture2D.whiteTexture);
    }
    static readonly Color cyan=new Color(0.27f,0.94f,1f,1f);
    void DrawLoading(string message,float s,float elapsed){
        float w=Mathf.Min(Screen.width*0.65f,320*s),x=(Screen.width-w)/2f,y=Screen.height*0.53f;
        // Ease in only on slower loads. The sweep indicates activity, not a completion percentage.
        float alpha=Mathf.Clamp01((elapsed-0.18f)/0.2f);
        Fill(new Rect(0,0,Screen.width,Screen.height),new Color(0.048f,0.065f,0.085f,alpha));
        Fill(new Rect(x,y,w,4*s),new Color(0.17f,0.22f,0.23f,alpha));
        float pos=0.5f-0.5f*Mathf.Cos(elapsed*2.6f);
        Fill(new Rect(x+pos*w*0.74f,y,w*0.26f,4*s),new Color(0.40f,0.70f,0.66f,alpha));
        if(loadingLabel==null)loadingLabel=new GUIStyle(label){alignment=TextAnchor.MiddleCenter};
        loadingLabel.fontSize=Mathf.Max(13,Mathf.RoundToInt(20*s));
        GUI.color=new Color(0.80f,0.83f,0.83f,alpha);
        GUI.Label(new Rect(0,y-56*s,Screen.width,44*s),message,loadingLabel);
    }
    void DrawSalePrompt(string text,float scale){
        float s=Mathf.Min(scale,Screen.width/590f,Screen.height/410f);
        float w=530*s,x=(Screen.width-w)*.5f,y=Screen.height*.54f;
        if(loadingLabel==null)loadingLabel=new GUIStyle(label){alignment=TextAnchor.MiddleCenter};
        loadingLabel.fontSize=Mathf.Max(12,Mathf.RoundToInt(21*s));
        float lines=Mathf.Max(70*s,loadingLabel.CalcHeight(new GUIContent(text),w-36*s)+10*s);
        float h=lines+113*s;
        y=Mathf.Clamp(y,12*s,Screen.height-h-12*s);
        Fill(new Rect(x-2*s,y-2*s,w+4*s,h+4*s),new Color(.76f,.54f,.26f));
        Fill(new Rect(x,y,w,h),new Color(.105f,.068f,.045f,.99f));
        GUI.color=new Color(1f,.81f,.48f);
        GUI.Label(new Rect(x,y+5*s,w,44*s),"<b>出售附魔物品</b>",loadingLabel);
        GUI.color=Color.white;
        GUI.Label(new Rect(x+18*s,y+49*s,w-36*s,lines),text,loadingLabel);
        Fill(new Rect(x+24*s,y+h-56*s,w-48*s,1*s),new Color(.45f,.32f,.19f));
        loadingLabel.fontSize=Mathf.Max(12,Mathf.RoundToInt(18*s));
        GUI.color=Color.white;
        GUI.Label(new Rect(x,y+h-54*s,w,48*s),"<color=#89E7CA><b>Y   确认出售</b></color>         <color=#E5D2B9>N / Esc   取消</color>",loadingLabel);
        sales.MarkShown();
    }
    void OnGUI(){
        if(!show || Event.current.type!=EventType.Repaint)return;
        float elapsed=0f;
        var loading=expeditions?.Loading(Time.realtimeSinceStartup,out elapsed);
        var notice=sales?.Notice;
        var prompt=sales?.Prompt;
        bool timed=clock?.Visible==true;
        bool caption=subtitles?.Visible==true;
        bool panel=current!=null && view && body.Length>0;
        bool historical=history?.Visible==true && Application.isFocused;
        if(!historical && !caption && !timed && loading==null && prompt==null && notice==null && !panel)return;
        Color old=GUI.color;int depth=GUI.depth;
        try{
            GUI.depth=-5000;
            float s=UiScale;
            if(label==null){
                font=Font.CreateDynamicFontFromOSFont(new[]{"Microsoft YaHei UI","Microsoft YaHei","SimHei","Arial"},18);
                label=new GUIStyle(GUI.skin.label){richText=true,wordWrap=true,font=font,padding=new RectOffset(),alignment=TextAnchor.UpperLeft};
                label.normal.textColor=Color.white;
            }
            if(loading!=null){DrawLoading(loading,s,elapsed);return;}
            if(prompt!=null){DrawSalePrompt(prompt,s);return;}
            if(historical)history.Draw(label,caption);
            if(caption)subtitles.Draw(label,s);
            if(timed){clock.Draw(label,s);return;}
            if(notice!=null){
                if(loadingLabel==null)loadingLabel=new GUIStyle(label){alignment=TextAnchor.MiddleCenter};
                loadingLabel.fontSize=Mathf.RoundToInt(20*s);
                var toast=new Rect((Screen.width-310*s)*.5f,Screen.height*.83f,310*s,44*s);
                Fill(toast,new Color(.11f,.07f,.04f,.96f));
                GUI.color=new Color(1f,.82f,.52f);
                GUI.Label(toast,notice,loadingLabel);
            }
            if(!panel)return;
            float pad=14*s,width=Mathf.Min(395*s,Screen.width*0.43f),inner=width-pad*2;
            float center=Mouse.current?.position.ReadValue().x??Screen.width/2f;
            var rect=view.CanvasContentRectTransform;
            if(rect){
                rect.GetWorldCorners(corners);
                var canvas=rect.GetComponentInParent<Canvas>();
                var camera=canvas && canvas.renderMode!=RenderMode.ScreenSpaceOverlay?canvas.worldCamera:null;
                center=RectTransformUtility.WorldToScreenPoint(camera,(corners[0]+corners[2])*0.5f).x;
            }
            float x=center>Screen.width/2f?pad:Screen.width-width-pad,y=pad;
            string text="<b><color=#FBD391>"+title+"</color></b>";
            if(body.Length>0)text+="\n"+body;
            var content=new GUIContent(text);
            label.fontSize=Mathf.Max(13,Mathf.RoundToInt(18*s));
            float h=label.CalcHeight(content,inner)+pad*2;
            while(h>Screen.height-pad*2 && label.fontSize>12){
                label.fontSize--; h=label.CalcHeight(content,inner)+pad*2;
            }
            h=Mathf.Min(h,Screen.height-pad*2);
            Fill(new Rect(x,y,width,h),new Color(0.035f,0.063f,0.10f,0.955f));
            Fill(new Rect(x,y,3*s,h),cyan);
            GUI.color=Color.white;
            GUI.Label(new Rect(x+pad,y+pad,inner,h-pad*2),content,label);
            if(!reportedDraw){reportedDraw=true;Logger.LogInfo($"First panel drawn ({width:0} x {h:0})");}
        }catch(Exception e){Warn(e);}finally{GUI.color=old;GUI.depth=depth;}
    }
}
}
