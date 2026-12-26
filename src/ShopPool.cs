using System;
using System.Collections.Generic;
using System.Linq;
using BazaarGameShared.Domain.Cards.Encounter.Event;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Game;
using BazaarGameShared.Domain.Prerequisites;
using BazaarGameShared.Domain.Prerequisites.Conditionals;
using BazaarGameShared.Domain.Spawning.SpawnBehaviors;
using BazaarGameShared.Domain.Spawning.SpawnFilters;
using BazaarGameShared.Domain.Spawning.SpawnFilters.Constraints;
using BazaarGameShared.Domain.Spawning.SpawnGroups;
using BazaarGameShared.Domain.Spawning.SpawningContexts;
using BazaarGameShared.Domain.Targeting;
using TheBazaar.UI;

namespace BazaarLensCN {
public sealed class ShopPool {
    public readonly List<AtlasCardPoolRow> Items=new List<AtlasCardPoolRow>();
    public ETier? FixedTier {get;private set;}
    readonly double[] probabilities=new double[4];
    public bool HasOdds {get;private set;}
    public bool Partial {get;private set;}

    public double Probability(ETier tier)=>(uint)tier<probabilities.Length?probabilities[(int)tier]:0;

    // All ordinary shop items in this build have consecutive tiers from
    // StartingTier through Diamond. Ties go to the higher available tier.
    public ETier? PreviewTier(ETier minimum){
        ETier? best=null;
        double high=0;
        for(int i=(int)minimum;i<probabilities.Length;i++){
            if(probabilities[i]>0 && probabilities[i]>=high){
                high=probabilities[i];
                best=(ETier)i;
            }
        }
        return best;
    }

    void SetOdds(TieredSpawnProbabilities day){
        if(FixedTier.HasValue){
            if(FixedTier.Value>ETier.Diamond)return;
            probabilities[(int)FixedTier.Value]=1;
        }else{
            if(day==null)return;
            // TierTable.Roll samples against the sum, not always 1 (e.g. day 12).
            float[] weights={day.Bronze,day.Silver,day.Gold,day.Diamond};
            double total=0;
            for(int i=0;i<weights.Length;i++){
                if(!(weights[i]>0) || float.IsInfinity(weights[i]))continue;
                probabilities[i]=weights[i];total+=weights[i];
            }
            if(total<=0)return;
            for(int i=0;i<weights.Length;i++)probabilities[i]/=total;
        }
        HasOdds=true;
    }

    public static bool Supports(TCardEncounterEvent shop) =>
        shop?.Tags?.Contains(ECardTag.Merchant)==true &&
        shop.SelectionContext?.SpawnContext is TSpawnContextQuery query && query.Groups?.Count>0;

    static bool HasHero(IConstraint rule) =>
        rule is ConstraintHero || rule is ConstraintIsOnlyHero ||
        (rule is ConstraintAnd andRule && andRule.Constraints.Any(HasHero)) ||
        (rule is ConstraintOr orRule && orRule.Constraints.Any(HasHero));

    // The extra hero groups in merchant templates require a specific skill.
    // Unknown prerequisites cannot safely be treated as unconditional.
    bool Available(TSpawnGroup group,HashSet<Guid> skills){
        if(group.Prerequisites==null)return true;
        foreach(var requirement in group.Prerequisites){
            if(requirement is TPrerequisiteCardCount count && count.Amount==1 &&
               count.Comparison==EComparisonOperator.GreaterThanOrEqual &&
               count.Subject is TTargetCardSection section && section.TargetSection==ETargetCardSectionTargetSection.SelfSkills &&
               section.Conditions is TCardConditionalId id && !id.IsNot){
                if(!skills.Contains(id.Id))return false;
            }else{Partial=true;return false;}
        }
        return true;
    }
    static bool AnyHero(List<ITSpawnBehavior> behaviors) =>
        behaviors?.OfType<TSpawnBehaviorIgnoreHero>().Any(b=>b.IgnoreHero)==true;

    public ShopPool(TCardEncounterEvent shop,AtlasCardPool pool,EHero hero,HashSet<Guid> skills,TieredSpawnProbabilities day){
        if(!Supports(shop))return;
        var query=(TSpawnContextQuery)shop.SelectionContext.SpawnContext;
        var tier=query.Behaviors?.OfType<TSpawnBehaviorTier>().FirstOrDefault();
        if(tier!=null && !tier.IsNot && tier.Tiers.Count==1)FixedTier=tier.Tiers.First();
        SetOdds(day);
        if(!HasOdds)return;
        bool exclude=query.Behaviors?.Any(b=>b is TSpawnBehaviorExcludePlayerHero)==true;
        var seen=new HashSet<Guid>();
        var ids=new List<Guid>();
        foreach(var group in query.Groups){
            if(group.Filters==null || !Available(group,skills))continue;
            foreach(var filter in group.Filters){
                bool unrestricted=AnyHero(query.Behaviors) || AnyHero(group.Behaviors) ||
                    filter is TSpawnFilterIdList || (filter is TSpawnFilterQuery f && HasHero(f.Constraints));
                ids.Clear();
                AtlasSpawnPool.Collect(filter,pool,ids);
                foreach(var id in ids){
                    var row=pool.Find(id);
                    if(row==null || row.Type!=ECardType.Item || !PreviewTier(row.Tier).HasValue)continue;
                    if(exclude){
                        if(row.Heroes.Contains(hero) || !row.Heroes.Any(h=>h!=EHero.Common))continue;
                    }else if(!unrestricted && !row.Heroes.Contains(hero))continue;
                    if(seen.Add(id))Items.Add(row);
                }
            }
        }
        Items.Sort((a,b)=>{
            int bySize=a.Size.CompareTo(b.Size);
            if(bySize!=0)return bySize;
            int byTier=a.Tier.CompareTo(b.Tier);
            return byTier!=0 ? byTier : StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name);
        });
    }
}
}
