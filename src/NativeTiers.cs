using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Cards.Item;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Effect.AuraActions;
using BazaarGameShared.Domain.Targeting;
using BazaarGameShared.Domain.Values;
using A=BazaarGameShared.Domain.Core.Types.ECardAttributeType;
using TheBazaar;
using TheBazaar.Tooltips;
using TheBazaar.UI.Tooltips;
using TheBazaar.Utilities;
using TMPro;

namespace BazaarLensCN {
public sealed class NativeTiers {
    const BindingFlags privateField=BindingFlags.Instance|BindingFlags.NonPublic;
    static readonly FieldInfo active=typeof(CardTooltipController).GetField("activeEffectObjects",privateField);
    static readonly FieldInfo passive=typeof(CardTooltipController).GetField("passiveEffectObjects",privateField);
    static readonly FieldInfo label=typeof(CardEffectTooltipController).GetField("textObject",privateField);
    // Skip rich text tags as complete tokens, including numbers in font names, colors and offsets.
    static readonly Regex tokens=new Regex(@"</?[a-zA-Z#][^>]*>|[+\-−]?\d+(?:[.,]\d+)?");
    const string grey="<color=#999999><size=85%>";
    const string end="</size></color>";
    public static string Series(string[] values,int index,string live) {
        string before=index==0?"":grey+string.Join("/",values.Take(index))+"/"+end;
        string after=index==values.Length-1?"":grey+"/"+string.Join("/",values.Skip(index+1))+end;
        return "<nobr>"+before+live+after+"</nobr>";
    }

    // Retain sprite identity even when the entire visible effect consists of one icon and a number.
    static string Shape(string raw,List<string> values) {
        return tokens.Replace(raw,m=>{
            if(m.Value[0]=='<')return m.Value.StartsWith("<sprite",StringComparison.OrdinalIgnoreCase)?m.Value:"";
            values?.Add(m.Value);
            return "\u001f";
        }).Trim();
    }
    // Native text can also change in place, without a new tooltip or a new card.
    // Use the current column as the anchor, independently for every number.
    static string LiveSeries(string[] values,int index,string live){
        if(values.All(v=>v==values[0]))return live;
        if(live==values[index])return Series(values,index,live);
        bool Parse(string s,out decimal n)=>decimal.TryParse(s.Replace('−','-').Replace(',','.'),
            NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out n);
        if(!Parse(live,out var now)||!Parse(values[index],out var baseline))return live;
        bool comma=live.Contains(",")||values.Any(s=>s.Contains(","));
        bool signed=live.StartsWith("-")||live.StartsWith("−")||values.Any(s=>s.StartsWith("-")||s.StartsWith("−"));
        for(int i=0;i<values.Length;i++){
            if(!Parse(values[i],out var v))return live;
            var n=v+(now-baseline);
            if(!signed && n<0)n=0;
            var text=n.ToString("0.################",CultureInfo.InvariantCulture);
            if(comma)text=text.Replace('.',',');
            if(n>=0 && values[i].StartsWith("+"))text="+"+text;
            if(n<0 && values[i].StartsWith("−"))text=text.Replace('-','−');
            values[i]=text;
        }
        return Series(values,index,live);
    }
    public static string Expand(string raw,string[] previews,int index) {
        if(string.IsNullOrEmpty(raw)||previews.Length<2||index<0||index>=previews.Length)return raw;
        if(raw.IndexOf("<sprite name=Fusion>",StringComparison.OrdinalIgnoreCase)>=0)return raw;
        var lines=raw.Split('\n');
        var variants=previews.Select(s=>s.Split('\n')).ToArray();
        for(int line=0;line<lines.Length;line++){
            string shape=Shape(lines[line],null);
            if(!shape.Contains("\u001f"))continue;
            var columns=new List<List<string>>();
            foreach(var variant in variants) {
                var nums=new List<string>();
                if(line>=variant.Length || Shape(variant[line],nums)!=shape)break;
                columns.Add(nums);
            }
            if(columns.Count!=previews.Length)continue;
            int slot=0;
            lines[line]=tokens.Replace(lines[line],m=>{
                if(m.Value[0]=='<')return m.Value;
                int i=slot++;
                var values=columns.Select(c=>c[i]).ToArray();
                return LiveSeries(values,index,m.Value);
            });
        }
        return string.Join("\n",lines);
    }

    public sealed class Block {
        public string[] Actions;
        public string[] Passives;
        // The game fills one slot per nonblank segment for both effect groups.
        static string[] Read(List<TooltipSegment> list){
            try {return list.Select(x=>x.Text).Where(x=>!string.IsNullOrWhiteSpace(x)).ToArray();}
            finally {list.ReturnTooltipSegments();}
        }
        public static Block Render(CardTooltipData tip) => new Block{
            Actions=Read(tip.GetActiveAbilityTooltipBlock()),
            Passives=Read(tip.GetPassiveTooltipBlock())
        };
    }

    sealed class Edit {
        public TMP_Text Text;
        public string Original,Output,Extra,MissingText,FilledText;
        public string[] Variants;
    }
    readonly List<Edit> edits=new List<Edit>();
    int current;
    Card tracked;
    readonly Dictionary<A,int> snapshot=new Dictionary<A,int>();
    // Exclude countdown ticks. The tier row uses the maximum cooldown.
    static bool Watch(A key)=>key!=A.Cooldown && key!=A.Haste && key!=A.Slow && key!=A.Freeze;
    public bool Changed(Card card){
        if(tracked==null)return false;
        if(!ReferenceEquals(tracked,card))return true;
        int count=0;
        if(card.Attributes!=null)foreach(var pair in card.Attributes){
            if(!Watch(pair.Key))continue;
            if(!snapshot.TryGetValue(pair.Key,out var v)||v!=pair.Value)return true;
            count++;
        }
        return count!=snapshot.Count;
    }
    public void Restore(){
        foreach(var edit in edits)
            if(edit.Text && edit.Output!=null && edit.Text.text==edit.Output) edit.Text.text=edit.Original;
        edits.Clear();
        tracked=null;
        snapshot.Clear();
    }
    public bool Refresh(){
        bool changed=false;
        foreach(var edit in edits){
            if(!edit.Text)continue;
            var raw=edit.Text.text;
            if(raw==edit.Output)continue;
            edit.Original=raw;
            var display=edit.MissingText!=null && raw==edit.MissingText ? edit.FilledText : raw;
            edit.Output=Expand(display,edit.Variants,current);
            if(!string.IsNullOrWhiteSpace(raw) && !string.IsNullOrEmpty(edit.Extra))
                edit.Output=edit.Output.TrimEnd()+"\n<size=85%>"+edit.Extra+"</size>";
            if(edit.Output!=raw){
                edit.Text.text=edit.Output;
                changed=true;
            }
        }
        return changed;
    }
    static CardEffectTooltipController[] Slots(CardTooltipController view,FieldInfo field) =>
        field?.GetValue(view) as CardEffectTooltipController[] ?? Array.Empty<CardEffectTooltipController>();
    static TMP_Text TextOf(CardEffectTooltipController effect) =>
        effect ? (label?.GetValue(effect) as TMP_Text ?? effect.GetComponent<TMP_Text>()) : null;
    internal static TMP_Text FontSource(CardTooltipController view){
        foreach(var effect in Slots(view,active).Concat(Slots(view,passive))){
            var text=TextOf(effect);
            if(text && text.font)return text;
        }
        return view.GetComponentInChildren<TMP_Text>(true);
    }
    void BindGroup(CardEffectTooltipController[] slots,Block[] blocks,Func<Block,string[]> lines){
        for(int i=0;i<slots.Length;i++){
            if(blocks.Any(b=>lines(b).Length<=i))break;
            var text=TextOf(slots[i]);
            if(text && !string.IsNullOrWhiteSpace(text.text))
                edits.Add(new Edit{Text=text,Variants=blocks.Select(b=>lines(b)[i]).ToArray()});
        }
    }
    public void Bind(CardTooltipController view,Block[] blocks,int index,string extra) {
        Restore();
        current=index;
        BindGroup(Slots(view,active),blocks,b=>b.Actions);
        BindGroup(Slots(view,passive),blocks,b=>b.Passives);
        if(edits.Count>0)edits[edits.Count-1].Extra=extra;
    }
    // Re-render two otherwise identical copies. Never replace a real zero,
    // other live modifiers, or an unrelated line in a recycled tooltip.
    void AddFallback(CardTooltipController view,CardTooltipData tip,ItemCard item,TCardItem template) {
        if(!item.Enchantment.HasValue || !template.TryGetEnchantmentTemplate(item.Enchantment.Value,out var enchant)
            || enchant?.Attributes==null || enchant.Attributes.Count==0)return;
        Card filled=null;
        foreach(var pair in enchant.Attributes){
            if(pair.Value==0 || item.Attributes?.ContainsKey(pair.Key)==true)continue;
            if(filled==null)filled=item.CreateCopy();
            filled.Attributes[pair.Key]=pair.Value;
        }
        if(filled==null)return;
        var before=Block.Render(new CardTooltipData(item.CreateCopy(),template));
        var after=Block.Render(new CardTooltipData(filled,template));
        void Attach(FieldInfo field,string[] from,string[] to){
            if(from.Length!=to.Length)return;
            var slots=Slots(view,field);
            for(int i=0;i<from.Length && i<slots.Length;i++){
                if(from[i]==to[i] || Shape(from[i],null)!=Shape(to[i],null))continue;
                var text=TextOf(slots[i]);
                if(!text)continue;
                var edit=edits.Find(x=>x.Text==text);
                if(edit==null){
                    edit=new Edit{Text=text,Variants=Array.Empty<string>()};
                    edits.Add(edit);
                }
                edit.MissingText=from[i];
                edit.FilledText=to[i];
            }
        }
        Attach(active,before.Actions,after.Actions);
        Attach(passive,before.Passives,after.Passives);
    }
    public void Prepare(CardTooltipController view,CardTooltipData tip,bool compare=true) {
        var original=tip.CardInstance;
        Restore();
        if(compare)PrepareComparison(view,tip);
        if(original is ItemCard item && item.Enchantment.HasValue && tip.CardTemplate is TCardItem template)
            AddFallback(view,tip,item,template);
        else if(edits.Count==0)return;
        tracked=original;
        if(original.Attributes!=null)foreach(var pair in original.Attributes)
            if(Watch(pair.Key))snapshot[pair.Key]=pair.Value;
    }
    void PrepareComparison(CardTooltipController view,CardTooltipData tip) {
        var original=tip.CardInstance;
        var template=tip.CardTemplate;
        var map=Details.Tiers(template);
        if(map==null)return;
        var keys=map.Keys.Where(k=>k>=template.StartingTier).OrderBy(k=>k).ToArray();
        int index=Array.IndexOf(keys,original.Tier);
        if(keys.Length<2 || index<0)return;
        var tiers=Details.Resolve(keys,map);
        // Resolve sparse tiers first. Apply the existing enchantment to each
        // independent copy before measuring the increase from the current tier.
        var allKeys=tiers.Last().Attributes.Keys.ToArray();
        var copies=keys.Select((k,i)=>{
            var copy=original.CreateCopy();
            copy.Tier=k;
            copy.Template=template;
            foreach(var key in allKeys)copy.Attributes.Remove(key);
            foreach(var pair in tiers[i].Attributes)copy.Attributes[pair.Key]=pair.Value;
            if(copy is ItemCard item && template is TCardItem it)TheBazaar.CardExtensions.ApplyPreviewEnchantment(it,item,copy.Attributes,item.Enchantment);
            return copy;
        }).ToArray();
        var factors=new Dictionary<A,float>();
        if(original is ItemCard enchanted && enchanted.Enchantment.HasValue && template is TCardItem t
            && t.TryGetEnchantmentTemplate(enchanted.Enchantment.Value,out var enchant) && enchant?.Auras!=null){
            foreach(var aura in enchant.Auras.Values){
                if(aura.Prerequisites?.Count>0 || !(aura.Action is TAuraActionCardModifyAttribute mod)
                    || mod.Operation!=EAttributeModifierOperation.Multiply || !(mod.Value is TFixedValue factor)
                    || !(mod.Target is TTargetCardSelf self) || self.Conditions!=null)continue;
                factors[mod.AttributeType]=factor.Value;
            }
        }
        // Work in raw units (including milliseconds). Scale only the difference
        // between tiers, since the live value already contains any enchantment.
        foreach(var key in allKeys){
            if(original.Attributes==null || !original.Attributes.TryGetValue(key,out int live)
                || !copies[index].Attributes.TryGetValue(key,out int basis))continue;
            double scale=factors.TryGetValue(key,out float multiplier)?multiplier:1d;
            for(int i=0;i<copies.Length;i++){
                if(!copies[i].Attributes.TryGetValue(key,out int target))continue;
                double projected=live+Math.Round(((double)target-basis)*scale);
                double min=basis>=0 && target>=0 && live>=0?0:int.MinValue;
                int value=(int)Math.Max(min,Math.Min(int.MaxValue,projected));
                copies[i].Attributes[key]=value;
                if(tiers[i].Attributes.ContainsKey(key))tiers[i].Attributes[key]=value;
            }
        }
        var blocks=copies.Select(copy=>Block.Render(new CardTooltipData(copy,template))).ToArray();
        var extra=Details.Rows(keys,tiers,false,index);
        var spawn=SpawnTiers.Row(copies,index);
        if(spawn.Length>0)extra=extra.Length==0?spawn:extra+"\n"+spawn;
        Bind(view,blocks,index,extra);
    }
}
}
