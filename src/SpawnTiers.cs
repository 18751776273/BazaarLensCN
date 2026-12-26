using System.Collections.Generic;
using System.Linq;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Effect;
using BazaarGameShared.Domain.Effect.Actions;
using BazaarGameShared.Domain.Spawning.SpawnBehaviors;
using BazaarGameShared.Domain.Spawning.SpawningContexts;
using BazaarGameShared.Domain.Spawning.SpawnFilters;
using BazaarGameShared.Domain.Spawning.SpawnFilters.Constraints;

namespace BazaarLensCN {
public static class SpawnTiers {
    static string Name(ETier tier)=>tier switch {
        ETier.Bronze=>"青铜", ETier.Silver=>"白银", ETier.Gold=>"黄金",
        ETier.Diamond=>"钻石", ETier.Legendary=>"传说", _=>""
    };
    static bool ItemOnly(IConstraint constraint)=>
        constraint is ConstraintCardType type && !type.IsNot && type.Types.Count==1 && type.Types.Contains(ECardType.Item)
        || constraint is ConstraintAnd all && all.Constraints.Any(ItemOnly);

    // A tier-table bypass alone does not grant inheritance. A group override
    // can invalidate the rule for part of a random pool.
    static bool? Inherits(List<ITSpawnBehavior> rules,bool fallback){
        if(rules==null)return fallback;
        bool? result=null;
        foreach(var rule in rules){
            if(rule is TSpawnBehaviorTier || rule is TSpawnBehaviorDownShiftTier)return null;
            if(rule is TSpawnBehaviorInheritTier tier){
                if(result.HasValue && result.Value!=tier.Inherits)return null;
                result=tier.Inherits;
            }
        }
        return result??fallback;
    }

    static IEnumerable<TCardAbility> Abilities(Card card){
        foreach(var ability in card.GetActiveAbilities())yield return ability;
        // Some item tiers refer to the dictionary key, while the client's
        // enumerator checks the nested Id (e.g. Cellar uses "2" vs "2f").
        var template=card.Template;
        var tiers=Details.Tiers(template);
        if(!(card is ItemCard) || tiers==null || !tiers.TryGetValue(card.Tier,out var tier))yield break;
        foreach(var key in tier.AbilityIds){
            if(template.Abilities.TryGetValue(key,out var ability) && !tier.AbilityIds.Contains(ability.Id))
                yield return ability;
        }
    }
    static string Label(Card card){
        bool inherits=false,other=false,itemsOnly=true;
        foreach(var ability in Abilities(card)){
            if(!(ability.Action is TActionGameSpawnCards spawn))continue;
            if(!(spawn.SpawnContext is TSpawnContextQuery q) || q.Groups==null || q.Groups.Count==0)return "";
            var rule=Inherits(q.Behaviors,false);
            if(!rule.HasValue)return "";
            foreach(var group in q.Groups){
                var local=Inherits(group.Behaviors,rule.Value);
                if(!local.HasValue)return "";
                if(!local.Value){other=true;continue;}
                inherits=true;
                itemsOnly &= group.Filters?.Count>0 && group.Filters.All(f=>f is TSpawnFilterQuery query && ItemOnly(query.Constraints));
            }
        }
        if(!inherits)return "";
        // Notes produce a socket effect and a separate enchanted item.
        if(other)return itemsOnly?"生成物品品质":"";
        return "产物品质";
    }

    public static string Row(Card[] copies,int index){
        if(copies.Length<2 || index<0 || index>=copies.Length)return "";
        var label=Label(copies[index]);
        if(label.Length==0)return "";
        var names=new string[copies.Length];
        for(int i=0;i<copies.Length;i++){
            if(i!=index && Label(copies[i])!=label)return "";
            names[i]=Name(copies[i].Tier);
            if(names[i].Length==0)return "";
        }
        var current=Details.Tint(copies[index].Tier,"<b>"+names[index]+"</b>");
        return label+"  "+NativeTiers.Series(names,index,current);
    }
}
}
