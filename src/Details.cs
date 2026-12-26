using System;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Cards.Item;
using BazaarGameShared.Domain.Cards.Skill;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Players;
using TheBazaar;
using TheBazaar.Tooltips;
using A = BazaarGameShared.Domain.Core.Types.ECardAttributeType;

namespace BazaarLensCN {
public static class Details {
    static readonly string[] colors = {"#EFAB79","#D5DFEA","#FFD367","#81DDFF","#E5A8FF"};
    static readonly Regex markup = new Regex(@"</?[a-zA-Z#][^>]*>");

    public static string Clean(string s) => markup.Replace(s??"", "").Replace("\r","").Replace("\u200B","").Trim();
    internal static string Tint(ETier t,string value) => "<color="+colors[(int)t]+">"+value+"</color>";
    static string Name(ETier t) => Tint(t,"铜银金钻传"[(int)t].ToString());
    public static Dictionary<ETier,TCardTier> Tiers(ITCard c) =>
        c is TCardItem item ? item.Tiers : (c as TCardSkill)?.Tiers;

    public static string Rows(ETier[] keys,TCardTier[] tiers,bool full,int current=-1) {
        var rows=new List<string>();
        foreach (var key in tiers.SelectMany(t=>t.Attributes.Keys).Distinct().OrderBy(k=>k)) {
            if (key==A.BuyPrice || key==A.SellPrice || key==A.Cooldown || key==A.Ammo) continue;
            if (!full && key!=A.CooldownMax && key!=A.AmmoMax && key!=A.CritChance && key!=A.TempoCost) continue;
            bool time=key==A.CooldownMax||key==A.ChargeAmount||key==A.FreezeAmount||key==A.SlowAmount||key==A.HasteAmount;
            string label=key switch {
                A.CooldownMax=>"冷却", A.DamageAmount=>"伤害", A.HealAmount=>"治疗", A.ShieldApplyAmount=>"护盾",
                A.PoisonApplyAmount=>"中毒", A.RegenApplyAmount=>"再生", A.BurnApplyAmount=>"灼烧", A.Multicast=>"多重施放",
                A.ChargeAmount=>"充能", A.HasteAmount=>"加速", A.SlowAmount=>"减速", A.FreezeAmount=>"冻结",
                A.AmmoMax=>"弹药", A.CritChance=>"暴击率", A.TempoCost=>"节奏消耗", _=>key.ToString().Replace("Custom_","参数 ")
            };
            var vals=tiers.Select(t=>t.Attributes.TryGetValue(key,out int v)?(time?(v/1000d).ToString("0.###"):v.ToString()):"—").ToArray();
            if(vals.Distinct().Count()>1) rows.Add(label+"  "+(current<0?string.Join("/",vals):NativeTiers.Series(vals,current,vals[current]))+(time?" 秒":key==A.CritChance?"%":""));
        }
        return string.Join("\n",rows);
    }
    public static TCardTier[] Resolve(ETier[] keys,Dictionary<ETier,TCardTier> map) {
        var attrs=new Dictionary<A,int>();
        return keys.Select(k=>{
            foreach(var pair in map[k].Attributes)attrs[pair.Key]=pair.Value;
            return new TCardTier {Attributes=new Dictionary<A,int>(attrs)};
        }).ToArray();
    }
    public static string Monster(TMonster monster,Func<Guid,string> lookup) {
        var p=monster?.Player;
        if(p==null)return "";
        string Format(TCardInstance c) {
            string title=Clean(lookup(c.TemplateId));
            if(string.IsNullOrWhiteSpace(title)) title="未知";
            return Name(c.Tier)+" "+title;
        }
        var items=p.Hand.Items.OrderBy(x=>x.SocketId).Select(Format).ToArray();
        var skills=p.Skills.Select(Format).ToArray();
        var result=new StringBuilder();
        if(p.Attributes.TryGetValue(EPlayerAttributeType.Level,out int level)) result.Append("Lv."+level+"   ");
        if(p.Attributes.TryGetValue(EPlayerAttributeType.HealthMax,out int hp)) result.Append("生命 "+hp+"   ");
        result.Append("装备 "+items.Length+"   技能 "+skills.Length);
        if(items.Length>0) result.Append("\n从左到右\n"+string.Join("  ·  ",items));
        if(skills.Length>0) result.Append("\n技能\n"+string.Join("  ·  ",skills));
        return result.ToString();
    }
    public static string Lookup(Guid id) {
        var t=Data.GetStatic()?.GetCardById(id);
        return t?.Localization?.Title?.GetLocalizedText() ?? t?.InternalName;
    }
}
}
