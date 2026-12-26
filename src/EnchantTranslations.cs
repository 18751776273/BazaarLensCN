using System.Collections.Generic;

namespace BazaarLensCN {
// Only used when a zh-CN translation is absent. Keep the native tokens so
// card attributes and target counts still use the game's current values.
internal static class EnchantTranslations {
    static readonly Dictionary<string,string> missing=Build();
    public static string Translate(string source,string localized){
        if(localized!=source || PlayerPreferences.Data.LanguageCode!="zh-CN")return localized;
        return missing.TryGetValue(source,out string result)?result:localized;
    }
    static Dictionary<string,string> Build(){
        var map=new Dictionary<string,string>();
        void AddDamageEffects(string en,string zh){
            map[en+"Shield equal to this item's Damage"]=zh+"获得等同于此物品伤害的护盾";
            map[en+"Heal equal to this item's Damage"]=zh+"治疗等同于此物品伤害的生命值";
            map[en+"Poison equal to 10% of this item's Damage"]=zh+"造成此物品伤害10%的剧毒";
            map[en+"Burn equal to 10% of this item's Damage"]=zh+"造成此物品伤害10%的灼烧";
            map[en+"Regen equal to 10% of this item's Damage"]=zh+"生命再生量提高此物品伤害的10%";
            map[en+"Haste it {ability.e1} second(s)"]=zh+"使其加速{ability.e1}秒";
        }
        void AddValues(string en,string zh,string value){
            map[en+"Shield "+value]=zh+"获得"+value+"护盾";
            map[en+"Heal "+value]=zh+"治疗"+value+"生命值";
            map[en+"Poison "+value]=zh+"造成"+value+"剧毒";
            map[en+"Burn "+value]=zh+"造成"+value+"灼烧";
            map[en+"Regen "+value]=zh+"生命再生量提高"+value;
        }
        AddDamageEffects("When you use an Instrument, ","使用乐器时，");
        const string adjacent="When you use an adjacent Tool or Instrument, ";
        AddDamageEffects(adjacent,"使用相邻的工具或乐器时，");
        map[adjacent+"Slow an item {ability.e1} second(s)"]="使用相邻的工具或乐器时，减速一件物品{ability.e1}秒";
        map[adjacent+"Freeze an item {ability.e1} second(s)"]="使用相邻的工具或乐器时，冻结一件物品{ability.e1}秒";
        map["This has double Damage and double Tempo gain"]="此物品的伤害和节奏获取量翻倍";
        AddValues("When you use the Weapon to the left, ","使用左侧的武器时，","{ability.e1 ?? aura.e2}");
        map["Your items to the right have +{aura.e1}% Crit Chance"]="右侧己方物品的暴击率+{aura.e1}%";
        AddValues("When you Haste, ","施加加速时，","{ability.e1}");
        map["When you Haste, deal {ability.e1} Damage"]="施加加速时，造成{ability.e1}伤害";
        map["Your Apparel and Instrument items are affected by Freeze and Slow for half as long"]="己方服饰和乐器受到的冻结和减速持续时间减半";
        map["Heal {aura.e1}"]="治疗{aura.e1}生命值";
        map["This has double Rage Gain and Charges for 1 more second"]="此物品的怒火获取量翻倍，充能额外增加1秒";
        map["and Slow all enemy's items {ability.e1} second(s)"]="并减速敌方所有物品{ability.e1}秒";
        map["and Freeze all enemy's items {ability.e1} second(s)"]="并冻结敌方所有物品{ability.e1}秒";
        map["And Haste all your items {ability.e1} second(s)"]="并加速己方所有物品{ability.e1}秒";
        map["and Shield yourself for {ability.e1}% of your Max Health"]="并获得等同于自身生命上限{ability.e1}%的护盾";
        map["and Poison {ability.e1}"]="并造成{ability.e1}剧毒";
        map["and Burn {ability.e1}"]="并造成{ability.e1}灼烧";
        map["and Regen {ability.e1}"]="并使生命再生量提高{ability.e1}";
        return map;
    }
}
}
