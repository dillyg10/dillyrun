using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Outcome = Dillyrun.MatchArchive.Outcome;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private sealed class HistoryHit
        {
            internal Rect Area;
            internal string Caption;
            internal Art Art;
            internal MatchArchive.Hero Hero;
            internal MatchArchive.Fight Fight;
            internal MatchArchive.Quest[] Quests;
            internal int Slot;
            internal bool Catalog;
        }

        private sealed class Row
        {
            private readonly HistoryWindow ui;
            internal readonly RectTransform Rect;
            internal readonly TextMeshProUGUI Toggle;
            internal bool Used;
            internal int Index=-1, FightIndex;
            private readonly Image background,hover;
            private readonly Button click,play;
            private readonly TextMeshProUGUI playLabel;
            private static readonly HistoryHit BlockedPlay=new() {
                Area=new Rect(43,103,134,32),Caption="You cannot replay old fights while in a run"
            };
            private readonly TextMeshProUGUI title,subtitle,date,duration;
            private readonly TextMeshProUGUI[] counters=new TextMeshProUGUI[3];
            private readonly List<Image> layers=new();
            private readonly List<TextMeshProUGUI> labels=new();
            private readonly List<HistoryHit> hints=new();
            private readonly List<(Image Image,GameObject Model,TextMeshProUGUI Initials)> pendingIcons=new();
            private MatchArchive.Fight snapshot;
            private MatchArchive.Quest[] quests;
            private MatchArchive.Hero owner;
            private float scale=1,origin;
            private float X(float x)=>origin+(x-origin)*scale;
            private float Y(float y)=>71+(y-71)*scale;
            private int usedLayers,usedLabels;
            private const float TeamStart=230, Pitch=138;
            private static readonly Color Green=new(.091f,.235f,.184f), Red=new(.285f,.123f,.118f);
            private static readonly Color FieldGreen=new(.073f,.158f,.135f), FieldRed=new(.201f,.105f,.107f);
            private static readonly Color Neutral=new(.127f,.151f,.153f), Black=new(.042f,.055f,.055f);

            internal Row(HistoryWindow ui)
            {
                this.ui=ui;
                Rect=Box(ui.content,"Match",0,0,Width,Height-6);
                // Keep the selectable's fade off the base result tint, including on
                // recycled rows that were previously showing a non-clickable fight.
                background=Fill(Rect,0,0,Width,Height-6,Neutral);
                hover=Fill(Rect,0,0,Width,Height-6,Color.clear);
                click=Rect.gameObject.AddComponent<Button>();
                click.transition=Selectable.Transition.None;
                click.targetGraphic=hover;
                click.onClick.AddListener((UnityAction)(Action)(()=> { if (FightIndex<0) ui.Expand(Index); }));
                Toggle=ui.Text(Rect,"+",5,44,32,51,29,Gold,TextAlignmentOptions.Center);
                title=ui.Text(Rect,"",43,5,174,29,23,Ivory);
                subtitle=ui.Text(Rect,"",43,35,174,22,17,Muted);
                duration=ui.Text(Rect,"",43,57,174,20,15,new Color(.68f,.71f,.70f));
                date=ui.Text(Rect,"",43,77,174,24,16,Muted);
                var area=BlockedPlay.Area;
                play=HistoryButton(Box(Rect,"Play in Playground",area.x,area.y,area.width,area.height),ui.font,"PLAY");
                playLabel=play.GetComponentInChildren<TextMeshProUGUI>(true);
                playLabel.fontSize=17;
                play.onClick.AddListener((UnityAction)(Action)(()=>
                {
                    if (Used && FightIndex>=0 && ui.expanded==Index && ui.target>0 && play.IsInteractable())
                        ui.PlayFight(ui.runs[Index],snapshot);
                }));
                Fill(Rect,218,14,1,114,Rule);
                Fill(Rect,1081,14,1,114,Rule);
                Fill(Rect,1495,14,1,114,Rule);
                string[] names={"Rush","Stall","Shards"};
                for (int i=0;i<3;i++)
                {
                    ui.Text(Rect,names[i],1512,14+i*38,79,36,17,Muted);
                    counters[i]=ui.Text(Rect,"",1581,14+i*38,73,36,20,i==2?Gold:Ivory,TextAlignmentOptions.MidlineRight);
                }
            }

            private Image Draw(float x,float y,float w,float h,Sprite sprite,Color color,float angle=0,Material material=null)
            {
                if (usedLayers==layers.Count) layers.Add(Fill(Rect,0,0,0,0,Color.white));
                var img=layers[usedLayers++];
                if (!img.gameObject.activeSelf) img.gameObject.SetActive(true);
                img.sprite=sprite;
                img.color=color;
                img.preserveAspect=sprite;
                img.material=material;
                var r=img.rectTransform;
                r.pivot=new Vector2(.5f,.5f);
                r.anchoredPosition=new Vector2(X(x),-Y(y));
                r.sizeDelta=new Vector2(w*scale,h*scale);
                r.localRotation=angle==0 ? Quaternion.identity : Quaternion.Euler(0,0,angle);
                return img;
            }

            private void Caption(string text,float x,float y,float w,float h,int size,Color ink)
            {
                if (usedLabels==labels.Count) labels.Add(ui.Text(Rect,"",0,0,w,h,size,ink,TextAlignmentOptions.Center));
                var label=labels[usedLabels++];
                label.gameObject.SetActive(true);
                label.rectTransform.anchoredPosition=new Vector2(X(x-w*.5f),-Y(y-h*.5f));
                label.rectTransform.sizeDelta=new Vector2(w*scale,h*scale);
                label.transform.SetAsLastSibling();
                label.fontSize=size*scale; label.color=ink; label.text=text;
            }

            private void EncounterBadge(MatchArchive.Fight fight)
            {
                int rule=fight.Encounter?.Rule??0;
                int group=MatchArchive.TrialGroup(fight.Stage);
                bool trial=fight.Trial;
                var icon=trial && group!=0 ? ui.Picture("Trial",1032+(group-5500)/3).Icon :
                    rule!=0 ? ui.Picture("Relic",rule).Icon : null;
                const float x=186,y=53;
                var color=trial ? new Color(.55f,.83f,1f) : Gold;
                Draw(x,y,29,29,null,color,45);
                Draw(x,y,26,26,null,Black,45);
                if (icon) Draw(x,y,26,26,icon,Color.white);
                else if (trial) Draw(x,y,23,23,SummaryIcon(0),color);
                else Caption("!",x,y,24,24,22,color);
                AddHint(x,y,42,MatchArchive.EncounterHint(fight));
            }

            private void AddHint(float x,float y,float side,string hint,Art art=default,int slot=-1)
            {
                if (art.Entry!=null || !string.IsNullOrWhiteSpace(hint)) hints.Add(new HistoryHit {
                    Area=new Rect(X(x-side/2),Y(y-side/2),side*scale,side*scale),
                    Caption=hint??art.Name??"Unknown", Art=art, Fight=snapshot, Hero=owner, Slot=slot, Quests=quests });
            }

            internal void Highlight(bool on)
            {
                if (hover.gameObject.activeSelf!=on) hover.gameObject.SetActive(on);
            }

            internal HistoryHit Hint(float x,float y)
            {
                var pos=new Vector2(x,y);
                // Disabled Unity buttons still participate in the history
                // window's manual hover test, even with input turned off.
                if (FightIndex>=0 && ui.playBlocked && BlockedPlay.Area.Contains(pos)) return BlockedPlay;
                foreach (var hint in hints) if (hint.Area.Contains(pos)) return hint;
                return null;
            }

            internal void UpdatePlay()
            {
                if (FightIndex<0 || snapshot==null) return;
                bool enabled=!ui.playBlocked && snapshot.Stage>0;
                play.interactable=enabled;
                play.targetGraphic.color=enabled ? new Color(.10f,.30f,.26f,.99f) : new Color(.28f,.28f,.28f);
                playLabel.color=enabled ? new Color(.98f,.95f,.83f) : new Color(.62f,.62f,.62f);
            }

            private void Icon(Art art,float x,float y,float size,bool diamond,int slot=-1)
            {
                if (art.Frame) Draw(x,y,size,size,art.Frame,Color.white);
                else
                {
                    float side=diamond ? size*.66f : size;
                    Draw(x,y,side,side,null,Rule,diamond ? 45 : 0);
                    Draw(x,y,side-2,side-2,null,Black,diamond ? 45 : 0);
                }
                float inner=size*(diamond?.68f:.86f);
                if (art.Icon) Draw(x,y,inner,inner,art.Icon,Color.white);
                else if (art.Name!=null) Caption("?",x,y,size,size,15,Muted);
                if (art.Estimated)
                {
                    Draw(x,y+13,13,13,null,Black);
                    Caption("?",x,y+13,14,16,14,Gold);
                }
                AddHint(x,y,diamond?size*.74f:size,art.Name,art,slot);
            }

            private void Hero(MatchArchive.Hero hero,float x,bool reserve,bool showDeaths)
            {
                owner=hero;
                origin=x;
                float slot=hero.Items.Length>3 ? 23 : 31;
                for (int i=0;i<hero.Items.Length;i++)
                {
                    // Slots 1–3 form the bottom row. Centre extra slots above
                    // those three without changing the underlying slot indices.
                    int inRow=Math.Min(3,hero.Items.Length-(i/3)*3);
                    float px=x+61+((i%3)-(inRow-1)*.5f)*(slot+2);
                    float py=hero.Items.Length>3 ? 42-25*(i/3) : 37;
                    Icon(ui.Picture("Item",hero.Items[i]),px,py,slot,false,i);
                }
                bool dead=showDeaths && hero.Dead;
                var heroArt=ui.Picture("Hero",hero.Id);
                const float y=97;
                float cx=x+31;
                if (heroArt.Icon)
                    Draw(cx,y,60,60,heroArt.Icon,dead?new Color(.64f,.64f,.64f):Color.white,0,dead?ui.desaturated:null);
                else Caption("?",cx,y,58,58,21,Muted);
                var frames=ui.heroFrames;
                var rim=FrameAt(frames,frames?.Length==4 ? hero.Rank-1 : hero.Rank);
                if (rim) Draw(cx,y,64,64,rim,Color.white);
                if (dead) Draw(cx-22,y+22,22,22,SummaryIcon(2),Color.white);
                AddHint(cx,y,62,heroArt.Name+(reserve?"   •   Reserve":"")+(dead?"   •   Died":""),heroArt);

                var main=ui.Picture("Passive",hero.Id);
                var second=ui.Picture("Active",hero.Active);
                if (!main.Icon) { main=second; second=default; }
                if (!second.Icon) second=ui.Specialization(hero);
                // The bench groups the two abilities and A/S modifiers as a diamond.
                var empty=new Art(null,null,ui.emptyFrame);
                float dx=x+92;
                Icon(main.Icon ? main : empty,dx,y-21,39,true);
                Icon(second.Icon || second.Name!=null ? second : empty,dx-21,y,39,true);
                Icon(hero.Modifiers.Length>0 ? ui.Picture("Upgrade",hero.Modifiers[0]) : empty,dx+21,y,39,true);
                Icon(hero.Modifiers.Length>1 ? ui.Picture("Upgrade",hero.Modifiers[1]) : empty,dx,y+21,39,true);
                owner=null;
            }

            private void Opponents(MatchArchive.Fight fight)
            {
                Caption("VS",859,71,42,36,18,Gold);
                var enemies=ui.Enemies(fight);
                if (enemies.Count==0) { Caption("Unavailable",976,71,184,40,16,Muted); return; }
                int lines=Math.Max(1,(enemies.Count+3)/4);
                int columns=(enemies.Count+lines-1)/lines;
                float pitch=Mathf.Min(56f,189f/columns,126f/lines);
                for (int i=0;i<enemies.Count;i++)
                {
                    int row=i/columns, inRow=Math.Min(columns,enemies.Count-row*columns);
                    float x=978+((i%columns)-(inRow-1)*.5f)*pitch, y=71+(row-(lines-1)*.5f)*pitch;
                    var enemy=enemies[i];
                    var model=(enemy.Entry as Il2CppEmber.Balancing.Sheets.Characters.Enemies.EnemyEntry)?.VisualConfig?.Prefab;
                    if (enemy.Icon && !enemy.Icon.name.Equals("Enemy_round",StringComparison.OrdinalIgnoreCase))
                        Draw(x,y,pitch-3,pitch-3,enemy.Icon,Color.white);
                    else
                    {
                        var icon=Draw(x,y,pitch-3,pitch-3,enemy.Icon,new Color(.36f,.38f,.39f));
                        var name=enemy.Name??"?";
                        Caption(name[..Math.Min(3,name.Length)].ToUpperInvariant(),x,y,pitch,pitch,13,Ivory);
                        if (model) pendingIcons.Add((icon,model,labels[usedLabels-1]));
                    }
                    AddHint(x,y,pitch,enemy.Name,enemy);
                }
            }

            internal void UpdateEnemies()
            {
                for (int i=pendingIcons.Count-1;i>=0;i--)
                {
                    var part=pendingIcons[i];
                    var sprite=ui.EnemyPicture(part.Model,out bool ready);
                    if (!ready) continue;
                    if (sprite)
                    {
                        part.Image.sprite=sprite;
                        part.Image.color=Color.white;
                        part.Initials.gameObject.SetActive(false);
                    }
                    pendingIcons.RemoveAt(i);
                }
            }

            private static string Duration(long ticks,bool detail)
            {
                if (ticks<=0) return "—";
                var time=TimeSpan.FromTicks(ticks);
                if (detail) return time.TotalMinutes>=1 ? $"{(int)time.TotalMinutes}m {time.Seconds:00}s" : $"{time.TotalSeconds:0.#}s";
                if (time.TotalHours>=1) return time.Minutes>0 ? $"({(int)time.TotalHours}h {time.Minutes}m)" : $"({(int)time.TotalHours}h)";
                return time.TotalMinutes>=1 ? $"({(int)time.TotalMinutes}m)" : $"({time.Seconds}s)";
            }

            internal void Bind(int index,int fightIndex)
            {
                Index=index; FightIndex=fightIndex;
                var run=ui.runs[index];
                ui.ResolveSpecializations(run);
                bool detail=fightIndex>=0;
                var f=detail ? run.Fights[fightIndex] : run.Last;
                snapshot=f;
                quests=detail ? f.Quests : run.FinalQuests ?? f.Quests;
                Rect.SetParent(detail ? ui.details : ui.content,false);
                usedLayers=usedLabels=0; hints.Clear(); pendingIcons.Clear();
                var result=detail ? f.Result : run.Result;
                bool win=result==Outcome.Victory;
                var ink=result==Outcome.Unknown ? Muted : win ? new Color(.60f,.91f,.73f) : new Color(1f,.62f,.55f);
                background.color=result==Outcome.Unknown ? Neutral : win ? detail?FieldGreen:Green : detail?FieldRed:Red;
                background.raycastTarget=true;
                click.enabled=!detail;
                play.gameObject.SetActive(detail);
                UpdatePlay();
                hover.color=new Color(.88f,1f,.84f,.07f);
                Highlight(false);
                Toggle.gameObject.SetActive(!detail);
                string outcome=win?"VICTORY":result==Outcome.Defeat?"DEFEAT":"INCOMPLETE";
                string location=$"Act {f.Act}  /  "+(f.Trial ? "Trial" : $"Fight {f.Number}");
                title.text=detail ? location : outcome;
                if (!detail && ui.matches!=null && ui.matches[index].Possible)
                {
                    Caption("?",190,20,44,26,18,Gold);
                    AddHint(190,20,40,"Possible match • The log leaves more than one choice.");
                }
                title.color=detail ? Ivory : ink;
                title.fontSize=detail ? 20 : 23;
                subtitle.text=detail ? outcome : run.Date.ToString("dd MMM yyyy",CultureInfo.InvariantCulture);
                subtitle.color=detail ? ink : Muted;
                duration.text=Duration(detail?f.Elapsed:run.Elapsed,detail);
                date.text=detail ? $"Battle {fightIndex+1}"+(f.Boss?"   •   Boss":"") :
                    result==Outcome.Defeat ? location : $"{run.Fights.Count} fights";
                Draw(detail?19:2,71,detail?2:4,detail?111:142,null,ink);
                if (!detail)
                {
                    if (run.Rift)
                    {
                        var mode=ui.Picture("Relic",900);
                        if (mode.Icon) Draw(56,119,30,30,mode.Icon,Color.white);
                        AddHint(56,119,30,"Red Rift",mode,Array.IndexOf(f.Relics,900));
                        Caption("Red Rift",113,119,78,26,16,Ivory);
                    }
                    else
                    {
                        Caption("Difficulty",82,119,82,26,16,Muted);
                        Caption(MatchArchive.DifficultyName(run.Difficulty),151,119,56,26,18,Gold);
                        AddHint(151,119,38,DifficultyHint(run.Difficulty));
                    }
                }
                int num=f.Party.Length+f.Reserve.Length;
                float space=detail?596:824;
                float step=Mathf.Min(Pitch,space/Mathf.Max(1,num));
                float start=TeamStart+(space-step*num)*.5f;
                for (int i=0;i<num;i++)
                {
                    bool reserve=i>=f.Party.Length;
                    if (i==f.Party.Length) Draw(start+i*step+1,71,2,104,null,Rule);
                    scale=Mathf.Min(1,step/Pitch);
                    Hero(reserve ? f.Reserve[i-f.Party.Length] : f.Party[i],start+i*step+(reserve?10:0)*scale,reserve,detail);
                    scale=1;
                }
                if (detail)
                {
                    Opponents(f);
                    if (f.Trial || f.Encounter!=null) EncounterBadge(f);
                }
                // The HUD uses interleaved diamond rows. Keep every tracked relic visible.
                int n=f.Relics.Length;
                int lines=n<=8 ? 1 : n<=16 ? 2 : 3;
                int columns=Mathf.Max(1,(n+lines-1)/lines);
                float size=Mathf.Min(53,377f/(columns+.5f),133f/(lines*.77f+.23f));
                float gap=size*.77f;
                for (int i=0;i<n;i++)
                {
                    int line=i%lines;
                    float x=1106+size*(.5f+i/lines+(line%2)*.5f);
                    Icon(ui.Picture("Relic",f.Relics[i]),x,71+(line-(lines-1)*.5f)*gap,size,true,i);
                }
                hints.Add(new HistoryHit { Area=new Rect(1495,0,Width-1495,Height-6),
                    Caption=!detail && run.Final!=null ? "Counters at run end" : "Counters at fight start   •   — means unavailable" });
                counters[0].text=Format(f.Rush); counters[1].text=Format(f.Stall); counters[2].text=Format(f.Shards);
                for (int i=usedLayers;i<layers.Count;i++) layers[i].gameObject.SetActive(false);
                for (int i=usedLabels;i<labels.Count;i++) labels[i].gameObject.SetActive(false);
            }
            private static string Format(int n) => n<0 ? "—" : n.ToString("N0",CultureInfo.InvariantCulture);
        }
    }
}
