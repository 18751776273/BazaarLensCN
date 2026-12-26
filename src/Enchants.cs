using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameClient.Domain.Tooltips;
using BazaarGameShared.Domain.Cards.Encounter.Pedestal.Behaviors;
using BazaarGameShared.Domain.Cards.Item;
using BazaarGameShared.Domain.Prerequisites;
using BazaarGameShared.Domain.Values;
using TheBazaar;
using TheBazaar.Tooltips;
using TheBazaar.Utilities;
using E=BazaarGameShared.Domain.Core.Types.EEnchantmentType;

namespace BazaarLensCN {
public static class Enchants {
    // Use the same icon, number and duration renderer as the current client.
    static readonly MethodInfo render=typeof(CardTooltipData).GetMethod("RenderTooltip",
        BindingFlags.Instance|BindingFlags.NonPublic,null,new[]{typeof(TooltipBuilder)},null);
    static string Color(E type)=>type switch {
        E.Golden=>"#FFD765",E.Heavy=>"#DAB590",E.Icy=>"#67D7FF",E.Turbo=>"#4FE4C9",
        E.Shielded=>"#FFE17C",E.Restorative=>"#AFED64",E.Toxic=>"#44D788",E.Fiery=>"#FFA55C",
        E.Deadly=>"#FF7764",E.Radiant=>"#CBFF95",E.Obsidian=>"#EE89BF",E.Mossy=>"#9AE85B",
        _=>"#FFF4E4"
    };
    public static string Build(ItemCard original,TCardItem template,Action<Exception> warn)=>
        Build(original,template,warn,EnchantOffers.Read());
    internal static string Build(ItemCard original,TCardItem template,Action<Exception> warn,EnchantOffers offers){
        if(template.Enchantments==null || template.Enchantments.Count==0)return "";
        if(render==null)throw new MissingMethodException("CardTooltipData.RenderTooltip");
        var rows=new List<string>();
        void Add(E key){
            if(key==original.Enchantment || !template.TryGetEnchantmentTemplate(key,out var enchant) ||
                enchant?.Localization?.Tooltips==null)return;
            try{
                var copy=(ItemCard)original.CreateCopy();
                copy.Template=template;
                copy.Attributes=TheBazaar.CardExtensions.BuildAttributeDictionaryForTier(original,template,copy.Tier);
                TheBazaar.CardExtensions.ApplyPreviewEnchantment(template,copy,copy.Attributes,key);
                var context=new TooltipContext(copy,template,new ValueContext(Data.Run,copy));
                var data=new CardTooltipData(copy,template);
                var effects=new List<string>();
                foreach(var tooltip in enchant.Localization.Tooltips){
                    if(tooltip?.Content==null)continue;
                    if(tooltip.Prerequisites?.Count>0 && !tooltip.Prerequisites.All(p=>p.IsSatisfiedBy(new PrereqContext(Data.Run,copy))))continue;
                    var text=EnchantTranslations.Translate(tooltip.Content.Text,tooltip.Content.GetLocalizedText());
                    if(string.IsNullOrWhiteSpace(text))continue;
                    var builder=TooltipBuilder.Create(context,text);
                    var effect=(string)render.Invoke(data,new object[]{builder});
                    if(string.IsNullOrWhiteSpace(effect) || effect.Contains("ability.") || effect.Contains("aura."))continue;
                    effects.Add(effect.Replace("<line-height=1.6em>","").Replace("</line-height>","").Replace("\r","").Replace("\n"," ").Trim());
                }
                if(effects.Count==0)return;
                string name=new LocalizableText(key.ToString()).GetLocalizedText();
                rows.Add("<color="+Color(key)+">"+name+"</color>  "+string.Join(" · ",effects));
            }catch(Exception ex){warn(ex.InnerException??ex);}
        }
        void Offer(ITPedestalBehavior effect){
            if(effect is TPedestalBehaviorEnchant fixedOffer)Add(fixedOffer.Enchantment);
            else if(effect is TPedestalBehaviorEnchantRandom)rows.Add("随机附魔 · 结果未确定");
        }
        if(offers.first==null){
            foreach(var key in template.Enchantments.Keys)Add(key);
        }else{
            Offer(offers.first);
            Offer(offers.second);
        }
        return string.Join("\n",rows);
    }
}
}
