using System;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Cards.Encounter.Pedestal;
using BazaarGameShared.Domain.Cards.Encounter.Pedestal.Behaviors;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Runs;
using TheBazaar;

namespace BazaarLensCN {
// A default value leaves the ordinary Alt catalog intact. Templates are
// immutable and shared, even when the client mutates RunState in place.
internal readonly struct EnchantOffers {
    internal readonly ITPedestalBehavior first,second;
    EnchantOffers(ITPedestalBehavior first,ITPedestalBehavior second=null){
        this.first=first;this.second=second;
    }
    internal bool Same(EnchantOffers other)=>ReferenceEquals(first,other.first) && ReferenceEquals(second,other.second);
    static ITPedestalBehavior Effect(TCardEncounterPedestal template){
        var effect=template?.Behavior;
        return effect is TPedestalBehaviorEnchant || effect is TPedestalBehaviorEnchantRandom ? effect : null;
    }
    static TCardEncounterPedestal Lookup(Guid id)=>Data.GetStatic()?.GetCardById(id) as TCardEncounterPedestal;
    internal static EnchantOffers Read(){
        var state=Data.CurrentState;
        if(state==null || Data.IsInCombat || Data.IsInPostCombat)return default;
        if(state.StateName==ERunState.Pedestal){
            if(!Guid.TryParse(state.CurrentEncounterId,out var id)){
                if(!Data.CurrentEncounterId.HasValue)return default;
                id=Data.CurrentEncounterId.Value;
            }
            return new EnchantOffers(Effect(Lookup(id)));
        }
        // Fate's Crossroads replaces Futura's choices with two level-up pedestals
        // without leaving Encounter. Only inspect the offers, never the parent pool.
        if(state.StateName!=ERunState.LevelUp && state.StateName!=ERunState.Encounter)return default;
        ITPedestalBehavior a=null,b=null;
        int left=int.MaxValue;
        void Add(Card card){
            if(card==null || card.Type!=ECardType.PedestalEncounter)return;
            var effect=Effect(card.Template as TCardEncounterPedestal ?? Lookup(card.TemplateId));
            if(effect==null || ReferenceEquals(a,effect) || ReferenceEquals(b,effect))return;
            int position=card.LeftSocketId.HasValue?(int)card.LeftSocketId.Value:int.MaxValue;
            if(a==null || position<left){b=a;a=effect;left=position;}
            else b=effect;
        }
        var selection=state.SelectionSet;
        bool haveKeys=selection?.Count>0,missing=false;
        if(haveKeys){
            foreach(var key in selection){
                if(string.IsNullOrEmpty(key))continue;
                var card=Data.GetCard(key);
                if(card==null)missing=true;
                else Add(card);
            }
        }
        if(!haveKeys || missing){
            // Selection and entity snapshots can trail the views. When IDs are
            // available, never mix in a departing encounter's old pedestals.
            foreach(var view in Data.CardAndSkillLookup.CardControllerDictionary.Values)
                if(view is EncounterController e && e && e.isActiveAndEnabled && e.IsSelectableEncounter &&
                    !e.IsHeroPortrait && e.CardData!=null && (!haveKeys || selection.Contains(e.CardData.InstanceId.Value)))
                    Add(e.CardData);
        }
        return new EnchantOffers(a,b);
    }
}
}
