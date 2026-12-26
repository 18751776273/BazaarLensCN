using System;
using System.Reflection;
using TheBazaar.UI.Tooltips;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarLensCN {
public sealed class TooltipLayout {
    static readonly FieldInfo bounds=typeof(BaseTooltipController).GetField("_canvasForWorldBounds",BindingFlags.NonPublic|BindingFlags.Instance);
    readonly Vector3[] corners=new Vector3[4];
    RectTransform canvas,main,limit;
    TextMeshProUGUI footer;
    CardTooltipController view;
    Vector3 originalScale,appliedScale;
    Vector2 lastSize;
    Vector3 anchor,clamped;
    bool moved;
    int pending;
    bool scaled;
    public void Dirty(CardTooltipController ctrl){
        view=ctrl;
        canvas=ctrl.ContentForWorldBounds;
        if(!canvas)return;
        main=canvas.Find("Tooltip_Main") as RectTransform;
        limit=bounds?.GetValue(ctrl) as RectTransform;
        pending=2;
    }
    public bool Show(CardTooltipController ctrl,string text){
        Dirty(ctrl);
        var sample=NativeTiers.FontSource(ctrl);
        if(!main || !sample || !sample.font)return false;
        if(!footer){
            var go=new GameObject("Lens_Enchantments",typeof(RectTransform));
            go.SetActive(false);
            go.transform.SetParent(main,false);
            footer=go.AddComponent<TextMeshProUGUI>();
            footer.raycastTarget=false;
            footer.alignment=TextAlignmentOptions.TopLeft;
            footer.richText=true;
            footer.enableAutoSizing=false;
            footer.fontSize=25;
            footer.lineSpacing=4;
            footer.margin=new Vector4(52,25,52,38);
            footer.rectTransform.pivot=new Vector2(.5f,1);
        }
        footer.transform.SetParent(main,false);
        footer.transform.SetAsLastSibling();
        footer.font=sample.font;
        footer.fontSharedMaterial=sample.fontSharedMaterial;
        footer.spriteAsset=sample.spriteAsset;
        footer.color=new Color32(255,233,198,255);
        footer.text=text;
        footer.gameObject.SetActive(true);
        return true;
    }
    // The desktop prefab stacks self-sized boxes. A top-down pass alone uses
    // the previous heights when the new text has just wrapped.
    public static void Rebuild(RectTransform canvas,RectTransform main){
        if(!canvas || !canvas.gameObject.activeInHierarchy)return;
        if(main){
            LayoutRebuilder.ForceRebuildLayoutImmediate(main);
            for(int i=0;i<main.childCount;i++){
                var child=main.GetChild(i) as RectTransform;
                if(child && child.gameObject.activeSelf && child.GetComponent<ContentSizeFitter>())
                    LayoutRebuilder.ForceRebuildLayoutImmediate(child);
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate(main);
        }
        LayoutRebuilder.ForceRebuildLayoutImmediate(canvas);
    }
    public void Update(){
        if(!canvas || !view)return;
        if(pending>0 || canvas.rect.size!=lastSize){
            if(footer && footer.gameObject.activeSelf && main){
                float width=main.rect.width;
                var margin=footer.margin;
                float height=footer.GetPreferredValues(footer.text,Mathf.Max(1,width-margin.x-margin.z),Mathf.Infinity).y;
                footer.rectTransform.sizeDelta=new Vector2(width,Mathf.Ceil(height)+margin.y+margin.w);
            }
            Rebuild(canvas,main);
            lastSize=canvas.rect.size;
            if(pending>0)pending--;
        }
        if(!limit || !view.PositioningRectTransform)return;
        if(!scaled || canvas.localScale!=appliedScale){
            originalScale=canvas.localScale;
            scaled=false;
        }
        // Fit the entire frame only if it would exceed the viewport. Preserve
        // the game's scale animation above this canvas and the space for tags.
        canvas.GetWorldCorners(corners);
        var size=limit.InverseTransformPoint(corners[2])-limit.InverseTransformPoint(corners[0]);
        if(size.x<=0 || size.y<=0 || limit.rect.height<=0 || limit.rect.width<=0)return;
        float ratio=Mathf.Min(limit.rect.width*.98f/size.x,limit.rect.height*.93f/size.y);
        if(scaled && originalScale.x>0)ratio*=appliedScale.x/originalScale.x;
        appliedScale=originalScale*Mathf.Min(1,ratio);
        if(canvas.localScale!=appliedScale)canvas.localScale=appliedScale;
        scaled=appliedScale!=originalScale;
        var rect=view.PositioningRectTransform;
        if(!moved || rect.localPosition!=clamped)anchor=rect.localPosition;
        view.KeepTooltipWithinBounds();
        clamped=rect.localPosition;
        moved=clamped!=anchor;
    }
    public void Clear(){
        if(footer && footer.gameObject.activeSelf)footer.gameObject.SetActive(false);
        if(canvas){
            if(scaled && canvas.localScale==appliedScale)canvas.localScale=originalScale;
            Rebuild(canvas,main);
            if(moved && view && view.PositioningRectTransform && view.PositioningRectTransform.localPosition==clamped)
                view.PositioningRectTransform.localPosition=anchor;
        }
        moved=scaled=false;
        canvas=main=limit=null;
        view=null;
        pending=0;
    }
    public void Dispose(){
        if(footer)UnityEngine.Object.Destroy(footer.gameObject);
    }
}
}
