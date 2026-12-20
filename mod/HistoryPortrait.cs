using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Sheets.Characters;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Balancing.Sheets.Abilities.ActiveAbilities;
using Il2CppEmber.Balancing.Sheets.Abilities.PassiveAbilities;
using Il2CppEmber.Balancing.Sheets.Characters.Classes;
using Il2CppEmber.Balancing.Sheets.Characters.Heroes;
using Il2CppEmber.Balancing.Sheets.Characters.Specializations;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.VisualFeedback;
using Il2CppEmber.Scopes.Application.Compendium;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2Cppgg.leyline.balancing.Data;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using Object=UnityEngine.Object;
using Stat=Il2CppEmber.Balancing.Sheets.Items.TargetStatType;
using SpecRef=Il2Cppgg.leyline.balancing.Data.BalancingRef<Il2CppEmber.Balancing.Sheets.Characters.Specializations.IHeroSpecializationEntry>;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private RectTransform portraitCard;
        private MiniHeroCard resultCard;
        private MatchArchive.Hero portraitOwner;
        private EnemyEntry enemyOwner;
        private readonly Dictionary<Stat,Sprite> statIcons=new();
        private readonly Dictionary<string,Sprite> tagIcons=new(StringComparer.OrdinalIgnoreCase);
        private static HeroClassEntry ClassEntry(int id) => BalancingExtensions.ToEntry(
            new BalancingRef<IHeroClassEntry>(new BalancingEntryId("HeroClass",id)))?.TryCast<HeroClassEntry>();

        private void LoadPortraitStyle()
        {
            foreach (var config in Resources.FindObjectsOfTypeAll<TagVisualConfig>())
                if (config && config._tagVisuals!=null)
                    foreach (var tag in config._tagVisuals)
                        if (!string.IsNullOrEmpty(tag.Tag) && tag.Icon) tagIcons[tag.Tag]=tag.Icon;
            foreach (var card in Resources.FindObjectsOfTypeAll<MiniHeroCard>())
                if (card && card._heroPortrait && card._heroStatsView) { resultCard=card; break; }
            if (resultCard && resultCard._heroStatsView._statTextList!=null)
                foreach (var pair in resultCard._heroStatsView._statTextList)
                    if (pair.StatView && pair.StatView._statIcon) statIcons[pair.Type]=pair.StatView._statIcon.sprite;
            if (!mod.statArt)
                foreach (var art in Resources.FindObjectsOfTypeAll<VisualFeedbackSingleton>())
                    if (art) { mod.statArt=art; break; }
        }

        private static Dictionary<Stat,decimal> BaseStats(ICharacterEntry c) => new() {
                [Stat.MaxHealth]=c.MaxHealth,[Stat.MaxMana]=c.MaxMana,[Stat.StartingMana]=c.StartingMana,
                [Stat.ManaRegen]=c.ManaRegen,[Stat.Attack]=c.Attack,[Stat.Magic]=c.Magic,
                [Stat.Defense]=c.Defense,[Stat.Crit]=c.Crit,[Stat.AttackSpeed]=c.AttackSpeed,
                [Stat.BaseAttackDamage]=c.BaseAttackDamage,[Stat.AttackRange]=c.AttackRange };

        // Build the base values with the game's own rank and specialization rules.
        private Dictionary<Stat,decimal> CardStats(MatchArchive.Hero h,HeroEntry hero)
        {
            var values=BaseStats(hero.Cast<ICharacterEntry>());
            try
            {
                var spec=SelectedSpecialization(h);
                var choice=spec==null ? new Il2CppSystem.Nullable<SpecRef>() :
                    new Il2CppSystem.Nullable<SpecRef>(new SpecRef(spec.Id));
                var stats=HeroChoice.BuildTooltipStats(new BalancingRef<IHeroEntry>(new BalancingEntryId("Hero",h.Id)),h.Rank,choice);
                values[Stat.MaxHealth]=stats.MaxHealth.Value.AsInt;
                values[Stat.MaxMana]=stats.MaxMana.Value.AsInt;
                values[Stat.StartingMana]=stats.StartingMana.Value.AsInt;
                values[Stat.ManaRegen]=stats.ManaRegen.Value.AsInt;
                values[Stat.BaseAttackDamage]=stats.BaseAttackDamage.Value.AsInt;
                values[Stat.Attack]=stats.Attack.Value.AsInt;
                values[Stat.Magic]=stats.Magic.Value.AsInt;
                values[Stat.AttackSpeed]=stats.AttackSpeed.Value.AsInt;
                values[Stat.Crit]=stats.Crit.Value.AsInt;
                values[Stat.Defense]=stats.Defense.Value.AsInt;
                values[Stat.AttackRange]=stats.AttackRange.Value.AsInt;
                values[Stat.OmniVamp]=stats.OmniVamp.Value.AsInt;
                values[Stat.DamageAmp]=stats.DamageAmp.Value.AsInt;
            }
            catch (Exception ex)
            {
                if (!warned) mod.LoggerInstance.Warning($"History portrait rank stats unavailable: {ex.Message}");
                warned=true;
            }
            void Add(Stat stat,decimal value) => values[stat]=values.GetValueOrDefault(stat)+value;
            if (h.Stats!=null) foreach (var change in h.Stats) Add((Stat)change.Key,change.Value);
            foreach (int id in h.Items)
                if (Picture("Item",id).Entry is ItemEntry item && item.StatModifications!=null)
                    foreach (var change in item.StatModifications) Add(change.TargetStat,change.Value);
            return values;
        }

        // MiniHeroCard exists only in the run scene. Use its portrait, frame and
        // stat art when available and the same 240 x 392 layout in the main menu.
        private void ShowPortrait(HistoryHit hit)
        {
            var entry=hit.Art.Entry as HeroEntry;
            var enemy=hit.Art.Entry as EnemyEntry;
            var h=hit.Hero;
            if (portraitCard && ((h!=null && portraitOwner==h) || (enemy!=null && enemyOwner==enemy)))
            { portraitCard.gameObject.SetActive(true); portraitCard.SetAsLastSibling(); return; }
            if (portraitCard) Object.Destroy(portraitCard.gameObject);
            portraitOwner=null;
            enemyOwner=null;
            var stats=enemy!=null ? BaseStats(enemy.Cast<ICharacterEntry>()) : CardStats(h,entry);
            var card=portraitCard=Box(panel,enemy!=null?"History EnemyCard":"History MiniHeroCard",0,0,240,392);
            card.anchorMin=card.anchorMax=card.pivot=new Vector2(.5f,.5f);
            card.gameObject.AddComponent<CanvasGroup>().blocksRaycasts=false;
            var mask=Box(card,"Card",0,0,240,392);
            mask.gameObject.AddComponent<RectMask2D>();
            Fill(mask,0,0,240,392,new Color(.025f,.034f,.037f));
            var visual=entry?.VisualConfig;
            var portrait=enemy!=null ? EnemyCardArt(enemy) : visual?.GetMediumPortraitForRank(h.Rank);
            if (!portrait && enemy==null) portrait=visual?.GetPortraitForRank(h.Rank);
            if (!portrait) portrait=hit.Art.Icon;
            if (portrait)
            {
                var face=enemy!=null ? Fill(mask,0,0,240,160,Color.white) : Fill(mask,-37,-26,300,420,Color.white);
                face.sprite=portrait;
                face.preserveAspect=true;
                if (enemy==null && resultCard && resultCard._heroPortrait._heroPortrait)
                {
                    var source=resultCard._heroPortrait._heroPortrait;
                    face.material=source.material;
                    face.color=source.color;
                }
            }
            Fill(mask,0,159,240,233,new Color(.052f,.069f,.072f,.96f));
            void Label(string text,float x,float y,float w,float height,int size,Color color)
            {
                var t=Text(mask,text,x,y,w,height,size,color,TextAlignmentOptions.Center);
                t.richText=true;
                t.spriteAsset=font.spriteAsset;
                t.enableAutoSizing=true;
                t.fontSizeMin=11;
                t.fontSizeMax=size;
            }
            void PictureAt(Sprite sprite,float x,float y,float side)
            {
                var img=Fill(mask,x-side/2,y-side/2,side,side,Color.white);
                img.sprite=sprite;
                img.preserveAspect=true;
            }
            // The recap puts hero tags on the left ribbon and classes on the right.
            var classes=new List<string>();
            var classTags=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var right=new List<Sprite>();
            foreach (var id in h?.Classes ?? Array.Empty<int>())
            {
                var cls=ClassEntry(id);
                if (cls==null) continue;
                string tag=cls.TagName ?? "";
                classTags.Add(tag);
                if (tagIcons.TryGetValue(tag,out var icon)) right.Add(icon);
                classes.Add(SourceName(cls,cls.NameLocaKey?.EnglishText));
            }
            void Ribbon(List<Sprite> icons,float x)
            {
                int n=Math.Min(5,icons.Count);
                if (n==0) return;
                Fill(mask,x-13,1,26,30*n+6,new Color(.035f,.046f,.05f,.92f));
                for (int i=0;i<n;i++) PictureAt(icons[i],x,20+30*i,20);
            }
            if (right.Count==classes.Count)
            {
                var left=new List<Sprite>();
                if (entry?._tags!=null)
                    foreach (var tag in entry._tags)
                        if (tag!=null && !classTags.Contains(tag) && tagIcons.TryGetValue(tag,out var icon)) left.Add(icon);
                Ribbon(left,14);
                Ribbon(right,226);
            }
            else
            {
                Fill(mask,0,0,240,23,new Color(.035f,.046f,.05f,.76f));
                Label(string.Join("  /  ",classes),4,0,232,22,15,Ivory);
            }
            Fill(mask,0,158,240,1,Rule);
            Label(hit.Art.Name.ToUpperInvariant(),6,159,228,32,21,Ivory);
            string Value(Stat type)=>stats.GetValueOrDefault(type).ToString("0.##",CultureInfo.InvariantCulture);
            Fill(mask,20,193,200,15,new Color(.16f,.65f,.29f));
            Label(Value(Stat.MaxHealth),20,191,200,19,16,Color.white);
            if (stats.GetValueOrDefault(Stat.MaxMana)>0)
            {
                Fill(mask,20,209,200,14,new Color(.13f,.21f,.33f));
                Fill(mask,20,209,200*Mathf.Clamp01((float)(stats.GetValueOrDefault(Stat.StartingMana)/stats[Stat.MaxMana])),14,new Color(.16f,.49f,.90f));
                Label($"{Value(Stat.StartingMana)} / {Value(Stat.MaxMana)}     +{Value(Stat.ManaRegen)}",20,207,200,18,14,Color.white);
            }
            void Cell(Art art,float x,float y,bool diamond)
            {
                var edge=Fill(mask,0,0,diamond?25:32,diamond?25:32,Rule);
                var rect=edge.rectTransform;
                rect.pivot=new Vector2(.5f,.5f); rect.anchoredPosition=new Vector2(x,-y);
                if (diamond) rect.localRotation=Quaternion.Euler(0,0,45);
                Fill(rect,1,1,rect.rect.width-2,rect.rect.height-2,new Color(.035f,.047f,.049f));
                if (art.Frame) PictureAt(art.Frame,x,y,diamond?38:33);
                if (art.Icon) PictureAt(art.Icon,x,y,diamond?26:29);
                if (art.Estimated)
                {
                    Fill(mask,x-6.5f,y+6.5f,13,13,Color.black);
                    Label("?",x-7,y+5,14,16,14,Gold);
                }
            }
            var items=h?.Items??Array.Empty<int>();
            float pitch=Mathf.Min(38,220f/Math.Max(1,items.Length));
            for (int i=0;i<items.Length;i++)
                Cell(Picture("Item",items[i]),120+(i-(items.Length-1)*.5f)*pitch,243,false);
            Stat[] keys={Stat.BaseAttackDamage,Stat.Attack,Stat.Magic,Stat.AttackSpeed,Stat.Crit,Stat.Defense,Stat.AttackRange,Stat.OmniVamp};
            string[] shortNames={"DMG","ATK","MAG","SPD","CRIT","DEF","RNG","VAMP"};
            for (int i=0;i<keys.Length;i++)
            {
                var key=keys[i];
                float x=39+i%4*54,y=(enemy==null?274:245)+i/4*40;
                if (statIcons.TryGetValue(key,out var icon) && icon) PictureAt(icon,x,y,18);
                // StatsIconAtlas names the fist BaseAttack. VisualFeedback's
                // BaseAttackDamage markup is not a valid sprite in this atlas.
                else if (key==Stat.BaseAttackDamage)
                    Label("<sprite name=\"BaseAttack\">",x-23,y-11,46,22,17,Ivory);
                else if (mod.statArt && mod.statArt.StatIconTexts.TryGetValue(key,out var tag) && !string.IsNullOrEmpty(tag))
                    Label(tag,x-23,y-11,46,22,17,Ivory);
                else Label(shortNames[i],x-23,y-10,46,20,13,Gold);
                Label(Value(key),x-26,y+8,52,20,16,Ivory);
            }
            var powers=new List<Art>();
            void Add(Art art) { if (art.Icon) powers.Add(art); }
            if (enemy==null)
            {
                Add(Picture("Active",h.Active)); Add(Picture("Passive",h.Id)); Add(Specialization(h));
                foreach (int id in h.Modifiers) Add(Picture("Upgrade",id));
                for (int i=0;i<powers.Count;i++) Cell(powers[i],120+(i-(powers.Count-1)*.5f)*45,366,true);
            }
            else
            {
                if (enemy.HasActiveAbility) Add(Picture("Active",enemy._activeAbilityID));
                if (enemy.HasPassiveAbility)
                {
                    try
                    {
                        var p=BalancingExtensions.ToEntry(enemy.PassiveAbilityRef)?.TryCast<PassiveAbilityEntry>();
                        if (p!=null) Add(new Art(p.Icon,SourceName(p,p.Title),passiveFrame));
                    }
                    catch (Exception) { /* Some boss phases only provide a model. */ }
                }
                Fill(mask,12,315,216,1,Rule);
                for (int i=0;i<powers.Count;i++)
                {
                    float y=353+(i-(powers.Count-1)*.5f)*34;
                    Cell(powers[i],30,y,true);
                    Label(powers[i].Name,52,y-15,180,30,16,Ivory);
                }
                if (powers.Count==0) Label("ENEMY",18,335,204,32,17,Muted);
            }
            var frame=resultCard ? resultCard.transform.Find("Card/Frame")?.GetComponent<Image>() : null;
            if (frame && frame.sprite)
            {
                var border=Fill(card,0,0,240,392,frame.color);
                border.sprite=frame.sprite;
                border.type=frame.type;
                border.fillCenter=frame.fillCenter;
            }
            else Border(card,Rule,2);
            portraitOwner=h;
            enemyOwner=enemy;
        }
    }
}
