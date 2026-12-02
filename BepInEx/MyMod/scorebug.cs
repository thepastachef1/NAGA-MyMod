using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using UnityEngine;

namespace MyMod
{
    // Restyles the game's on-screen score bar (ScoreclockManager). Everything is driven by Mods/ScoreBug/scorebug.txt,
    // which reloads about once a second, so changes show up without restarting the game.
    // On the first launch it also writes Mods/ScoreBug/hierarchy.txt: every piece of the bar, with positions, sizes and fonts.
    [BepInPlugin("hazen.mymod.scorebug", "Score Bug", "1.29.92")]
    public class ScoreBug : BaseUnityPlugin
    {
        static string dir, cfgPath, hierPath;
        DateTime cfgTime = DateTime.MinValue;
        float nextCfgCheck, nextFind;

        Type mgrType;
        Component mgr;
        readonly Dictionary<string, FieldInfo> fields = new Dictionary<string, FieldInfo>();

        // settings
        bool enabledCfg = true;
        float scale = 1f, uiScale = 1f, textScale = 1f, scoreScale = 1f, clockScale = 1f, panelAlpha = -1f;
        float offX, offY;
        Color? homeC, awayC, textC, scoreC, clockC, ddC;
        string fontName = "", fontNames = "", fontScores = "", fontClock = "", fontDd = "";
        readonly HashSet<string> hide = new HashSet<string>();
        readonly HashSet<string> hideObjects = new HashSet<string>();
        class ObjMod { public float dx, dy, sc = 1f; public bool hide, noSprite, hasPos, hasSize; public float px, py, sw, sh; public string fontName; public float width = -1f; public float scaleSet = -1f; public Color? col; }
        readonly Dictionary<string, ObjMod> objMods = new Dictionary<string, ObjMod>();
        class ObjState { public Transform t; public Vector3 basePos, baseScale, lastPos, lastScale; public bool active, have; public Component colorComp; public Color origColor; public bool colorSet; public object origSprite; public bool spriteSet; public Vector2 origSize; public bool sizeSet; public Component fontComp; public PropertyInfo fontProp, spriteProp; }
        readonly HashSet<int> touchedBuf = new HashSet<int>();
        readonly Dictionary<int, ObjState> objStates = new Dictionary<int, ObjState>();
        readonly Dictionary<string, List<Transform>> byPath = new Dictionary<string, List<Transform>>();
        readonly List<string> modKeys = new List<string>();
        class PanelSpec { public bool above; public string parent; public float l, b, r, t; public Color col; }
        readonly List<PanelSpec> panelSpecs = new List<PanelSpec>();
        readonly List<GameObject> madePanels = new List<GameObject>();
        bool panelsDirty = true;
        bool pcBox; float pcWarn = 5f, pcPad = 6f, pcTopGap = 2f; Vector2 pcOrigSize, pcOrigPos;
        Color pcNormalBg = new Color(0f, 0f, 0f, 0.9f), pcNormalText = new Color(1f, 0.85f, 0.1f, 1f), pcWarnBg = new Color(0.84f, 0.1f, 0.14f, 1f), pcWarnText = new Color(1f, 1f, 1f, 1f);
        GameObject pcPanel; Component pcPanelImg;

        // remembered originals
        readonly Dictionary<int, Vector3> origScale = new Dictionary<int, Vector3>();
        readonly Dictionary<int, Vector3> origPos = new Dictionary<int, Vector3>();
        readonly Dictionary<int, float> origFont = new Dictionary<int, float>();
        readonly HashSet<int> forcedOff = new HashSet<int>();
        readonly Dictionary<string, List<Transform>> byName = new Dictionary<string, List<Transform>>();
        object fontAsset;
        string fontAppliedFor = null;
        int fontCfgVersion, fontDoneVersion = -1;
        readonly Dictionary<int, object> origFontAsset = new Dictionary<int, object>();
        readonly HashSet<int> noWrapDone = new HashSet<int>();


        // score_outline N (pixels, 0 = off): a thin outline on the two score numbers, drawn as eight black copies of the text a hair away, just behind the real digits. No font / material is touched.
        float scOutline = 1.5f; Color scOutlineCol = new Color(0f, 0f, 0f, 1f);
        readonly Dictionary<Component, List<GameObject>> scClones = new Dictionary<Component, List<GameObject>>();
        static readonly Vector2[] scDirs = { new Vector2(1f, 0f), new Vector2(-1f, 0f), new Vector2(0f, 1f), new Vector2(0f, -1f), new Vector2(0.75f, 0.75f), new Vector2(-0.75f, 0.75f), new Vector2(0.75f, -0.75f), new Vector2(-0.75f, -0.75f) };
        // the scoring popups (TD, PAT, 2pt, FG good / no good, safety ...) all use the scorebug's one "shiny" popup text
        static readonly string[] popupF = { "scorePopup_Txt" };
        float ppOutline = 2f;
        void ApplyScoreOutline() { ApplyOutlineSet(scoreF, scOutline); ApplyOutlineSet(popupF, ppOutline); }
        static readonly string[] scRectProps = { "sizeDelta", "anchorMin", "anchorMax", "pivot" };
        static readonly string[] tmpSyncNames = { "enableAutoSizing", "fontSizeMin", "fontSizeMax", "characterSpacing", "wordSpacing", "lineSpacing", "paragraphSpacing", "fontStyle", "alignment", "margin", "enableWordWrapping", "textWrappingMode", "overflowMode", "richText", "maxVisibleCharacters", "horizontalAlignment", "verticalAlignment" };
        static readonly Dictionary<Type, PropertyInfo[]> tmpSyncProps = new Dictionary<Type, PropertyInfo[]>();
        static void SyncTmp(Component src, Component dst)
        {
            Type t = src.GetType(); PropertyInfo[] ps;
            if (!tmpSyncProps.TryGetValue(t, out ps))
            {
                List<PropertyInfo> l = new List<PropertyInfo>();
                foreach (string n in tmpSyncNames) { PropertyInfo p = t.GetProperty(n); if (p != null && p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0) l.Add(p); }
                ps = l.ToArray(); tmpSyncProps[t] = ps;
            }
            foreach (PropertyInfo p in ps)
            {
                try { object a = p.GetValue(src, null), b = p.GetValue(dst, null); if (!object.Equals(a, b)) p.SetValue(dst, a, null); } catch { }
            }
        }

        void ApplyOutlineSet(string[] fields, float thick)
        {
            foreach (string f in fields)
            {
                Component c = GetC(f); if (c == null) continue;
                List<GameObject> L; scClones.TryGetValue(c, out L);
                if (thick <= 0.01f)
                {
                    if (L != null) { foreach (GameObject g0 in L) if (g0 != null) UnityEngine.Object.Destroy(g0); scClones.Remove(c); }
                    continue;
                }
                if (L == null || L.Count == 0 || L[0] == null)
                {
                    if (L != null) foreach (GameObject g0 in L) if (g0 != null) UnityEngine.Object.Destroy(g0);
                    L = new List<GameObject>();
                    MethodInfo inst = typeof(UnityEngine.Object).GetMethod("Instantiate", new Type[] { typeof(UnityEngine.Object), typeof(Transform) });
                    for (int k = 0; k < scDirs.Length; k++)
                    {
                        GameObject g = (GameObject)inst.Invoke(null, new object[] { c.gameObject, c.transform.parent });
                        g.name = "SB_ScoreOutline"; g.transform.SetSiblingIndex(c.transform.GetSiblingIndex());      // inserted in front of the real text in the list = drawn behind it
                        L.Add(g);
                    }
                    scClones[c] = L;
                }
                Transform ot = c.transform; bool act = c.gameObject.activeInHierarchy;
                PropertyInfo en = c.GetType().GetProperty("enabled"); if (en != null && en.GetValue(c, null) is bool && !(bool)en.GetValue(c, null)) act = false;
                Vector2 ap = GetV2(ot, "anchoredPosition");
                string tx = TextOf(c); Color oc = GetColor(c);
                PropertyInfo fsP = c.GetType().GetProperty("fontSize"), fnP = c.GetType().GetProperty("font");
                for (int k = 0; k < L.Count; k++)
                {
                    GameObject g = L[k]; if (g == null) continue;
                    if (g.activeSelf != act) g.SetActive(act);
                    if (!act) continue;
                    Component gc = g.GetComponent(c.GetType()); if (gc == null) continue;
                    Transform gt = g.transform;
                    // the copy must match the real text exactly (the two-minute-warning banner reuses this text with its own size, spacing and layout)
                    foreach (string rn in scRectProps) { Vector2 ra = GetV2(ot, rn), rb = GetV2(gt, rn); if (Math.Abs(ra.x - rb.x) > 0.01f || Math.Abs(ra.y - rb.y) > 0.01f) SetV2(gt, rn, ra); }
                    SyncTmp(c, gc);
                    Vector2 want = ap + scDirs[k] * thick;
                    Vector2 have = GetV2(gt, "anchoredPosition");
                    if (Math.Abs(have.x - want.x) > 0.01f || Math.Abs(have.y - want.y) > 0.01f) XPos(gt, want);
                    if (gt.localScale != ot.localScale) gt.localScale = ot.localScale;
                    if (TextOf(gc) != tx) SetTextOf(gc, tx);
                    if (fsP != null) { object a = fsP.GetValue(c, null), b = fsP.GetValue(gc, null); if (a != null && !a.Equals(b)) fsP.SetValue(gc, a, null); }
                    if (fnP != null) { object a = fnP.GetValue(c, null), b = fnP.GetValue(gc, null); if (a != null && !object.ReferenceEquals(a, b)) fnP.SetValue(gc, a, null); }
                    Color bc = new Color(scOutlineCol.r, scOutlineCol.g, scOutlineCol.b, oc.a);
                    if (Differs(GetColor(gc), bc)) SetColor(gc, bc);
                }
            }
        }

        static readonly string[] logoF = { "homeLogo_Img", "awayLogo_Img" };
        static readonly string[] timeoutF = { "homeTimeouts_Img", "awayTimeouts_Img" };
        static readonly string[] possF = { "homePossessionIndicator_Img", "awayPossessionIndicator_Img", "homePossessionArrow_Img", "awayPossessionArrow_Img" };
        static readonly string[] bgF = { "homeBackground_Img", "awayBackground_Img" };
        static readonly string[] nameF = { "homeTeam_Txt", "awayTeam_Txt" };
        static readonly string[] scoreF = { "homeScore_Txt", "awayScore_Txt" };
        static readonly string[] clockF = { "gameClock_Txt", "playClock_Txt" };
        static readonly string[] otherTxtF = { "quarter_Txt", "downAndDistance_Txt", "yardline_Txt" };

        // adds the referee settings (with their defaults and explanations) to scorebug.txt once, if they are not in the file yet
        void RefEnsureConfig()
        {
            if (!File.Exists(cfgPath)) return;
            string cur = File.ReadAllText(cfgPath);
            if (cur.IndexOf("referee_reverb", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // an older referee section: add any settings that came later, each right under the one it belongs to
                RefInsertAfter("referee_echo_mix", "referee_echo_feedback", "40", "echo feedback in percent: how loud each repeat is compared with the one before it (0 = a single echo, 40 = fades quickly, 100 = repeats never fade, so keep it under about 80)");
                RefInsertAfter("referee_lead_gap", "referee_result_distance", "1", "after a penalty decision, say the resulting down and distance: 1 = \"Second down. Five.\", 0 = only \"Second down.\"");
                RefInsertAfter("referee_result_distance", "referee_yards", "0", "1 = the referee also says the yardage (\"Ten yards.\") after an accepted penalty; 0 = leaves it out");
                RefInsertAfter("referee_reverb", "referee_reverb_mix", "1.0", "how much of the reverb you hear: 1 = the preset as is, 0.5 = quieter, 0 = none, up to about 3 = louder");
                RefInsertAfter("referee_reverb_mix", "referee_reverb_decay_ms", "0", "how long the reverb rings out, in milliseconds (0 = the preset's own length; try 800 to 6000)");
                return;
            }
            string nl = "\n";
            string blk = nl + "# ---------------- referee audio ----------------" + nl
              + "# clips live in Mods/ScoreBug/audio/referee (filenames from referee_recording_table.csv)" + nl
              + "# 1 = referee on, 0 = off" + nl + "referee 1" + nl
              + "# loudness of the referee, 1.0 = as recorded" + nl + "referee_volume 1.0" + nl
              + "# extra seconds between spoken clips (can be 0)" + nl + "referee_gap 0" + nl
              + "# seconds between a tens lead-in (twenty-) and the ones digit; negative = starts early / overlaps" + nl + "referee_lead_gap -0.08" + nl
              + "# after a penalty decision, say the resulting down and distance: 1 = Second down, five. 0 = only Second down." + nl + "referee_result_distance 1" + nl
              + "# 1 = the referee also says the yardage (Ten yards.) after an accepted penalty; 0 = leaves it out" + nl + "referee_yards 0" + nl
              + "# 1 = wait for the commentators to stop talking (up to 6 s), 0 = talk over them" + nl + "referee_wait_commentary 0" + nl
              + "# ---- stadium speaker effects ----" + nl
              + "# 1 = effects on, 0 = off (dry voice)" + nl + "referee_fx 1" + nl
              + "# cuts low rumble, in Hz (0 = off)" + nl + "referee_highpass 280" + nl
              + "# cuts the highs for the PA-speaker sound, in Hz (0 = off; lower = more muffled)" + nl + "referee_lowpass 4200" + nl
              + "# echo delay in milliseconds (try 200 to 350 for a bigger stadium)" + nl + "referee_echo_ms 140" + nl
              + "# echo loudness, 0 to 1 (0 = no echo)" + nl + "referee_echo_mix 0.3" + nl
              + "# echo feedback in percent: how loud each repeat is compared with the one before it (0 = a single echo, 40 = fades quickly, 100 = repeats never fade, so keep it under about 80)" + nl + "referee_echo_feedback 40" + nl
              + "# room reverb: Off, Room, Auditorium, Concerthall, Arena, Hangar, Stoneroom, Cave, City, Plain ..." + nl + "referee_reverb Arena" + nl
              + "# how much of the reverb you hear: 1 = the preset as is, 0.5 = quieter, 0 = none, up to about 3 = louder" + nl + "referee_reverb_mix 1.0" + nl
              + "# how long the reverb rings out, in milliseconds (0 = the preset's own length; try 800 to 6000)" + nl + "referee_reverb_decay_ms 0" + nl
              + "# speaker grit, 0 to 1 (0 = clean; 0.1 to 0.3 = horn-speaker crunch)" + nl + "referee_distortion 0" + nl
              + "# to hear a call without a game, remove the # from the next line and save (put it back or delete it afterwards)" + nl
              + "# referee_test foul_holding,side_offense,num_number,num_70_lead,num_4,yds_10,res_loss_of_down" + nl;
            File.AppendAllText(cfgPath, blk);
        }

        // adds the PA announcer settings to scorebug.txt once
        void PaEnsureConfig()
        {
            if (!File.Exists(cfgPath)) return;
            string cur = File.ReadAllText(cfgPath);
            if (cur.IndexOf("pa_hype_min_gain", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                RefInsertAfter("pa", "pa_setup", "1", "1 = before each snap the announcer says the down, distance and ball spot (\"Second and thirteen, from their own thirty-two yard line\"), 0 = off");
                RefInsertAfter("pa", "pa_folder", "audio/PA", "folder with the announcer clips (pa_*.wav): Mods/ScoreBug/audio/PA, separate from the referee folder");
                RefInsertAfter("pa_folder", "pa_volume", "1.0", "loudness of the announcer on top of referee_volume (1.0 = same)");
                RefInsertAfter("pa_volume", "pa_gap", "-0.1", "seconds between announcer clips; negative = the next clip starts early so they flow together");
                RefInsertAfter("pa_gap", "celeb", "0", "1 = the game's own player celebrations are triggered from the play result (touchdown, turnover); 0 = off while testing");
                RefInsertAfter("celeb", "celeb_teams", "home", "whose players celebrate: home, away or both");
                return;
            }
            string nl = "\n";
            string blk = nl + "# ---------------- PA announcer ----------------" + nl
              + "# the clips (pa_*.wav) go in Mods/ScoreBug/audio/PA; the announcer speaks after every play and shares the referee's volume / echo / reverb settings" + nl
              + "# 1 = announcer on, 0 = off (needs sfx 1)" + nl + "pa 1" + nl
              + "# 1 = before each snap the announcer says the down, distance and ball spot, 0 = off" + nl + "pa_setup 1" + nl
              + "# folder with the announcer clips (pa_*.wav)" + nl + "pa_folder audio/PA" + nl
              + "# loudness of the announcer on top of referee_volume (1.0 = same)" + nl + "pa_volume 1.0" + nl
              + "# seconds between announcer clips; negative = the next clip starts early so they flow together" + nl + "pa_gap -0.1" + nl
              + "# 1 = use the energized _h clips when the home team does well, 0 = always the neutral clips" + nl + "pa_hype 1" + nl
              + "# 1 = say jersey numbers where the game shows them, 0 = never" + nl + "pa_numbers 1" + nl
              + "# a home gain of at least this many yards gets the energized clips" + nl + "pa_hype_min_gain 8" + nl
              + "# a home gain of at least this many yards is introduced with \"BIG play!\"" + nl + "pa_big_play 20" + nl
              + "# seconds to wait for the game's play text before announcing from the flags alone" + nl + "pa_wait 6" + nl
              + "# on-demand test, e.g.:  pa_test rush 12 home c28   (kinds: rush pass sack incomplete int fumble td safety tod blocked fg xp two touchback faircatch return; words: home away miss turn first, c/p/r/d/t/k/u + jersey number)" + nl
              + "# pa_test pass 25 home p12 r88 first" + nl;
            File.AppendAllText(cfgPath, blk);
        }

        void RefInsertAfter(string afterKey, string newKey, string val, string comment)
        {
            string cur = File.ReadAllText(cfgPath);
            if (System.Text.RegularExpressions.Regex.IsMatch(cur, @"(^|\n)\s*" + newKey + @"[\s=]")) return;
            List<string> ls = new List<string>(cur.Replace("\r\n", "\n").Split('\n'));
            int at = -1;
            for (int i = 0; i < ls.Count; i++)
            {
                string t = ls[i].Trim().ToLowerInvariant();
                if (t.StartsWith(afterKey + " ") || t.StartsWith(afterKey + "\t") || t.StartsWith(afterKey + "=")) at = i;
            }
            if (at < 0) { File.AppendAllText(cfgPath, "\n# " + comment + "\n" + newKey + " " + val + "\n"); return; }
            ls.Insert(at + 1, newKey + " " + val);
            ls.Insert(at + 1, "# " + comment);
            File.WriteAllText(cfgPath, string.Join("\n", ls.ToArray()));
        }

        // ---------------------------------------------------------------- play-log event recorder (v1.10.0)
        // Patches Axis.PlayLog.Add so every game-log event is written to Mods/ScoreBug/playlog_events.txt (fresh file each launch,
        // capped at 20000 lines). Used to learn the real wording of penalty / clock / score events for the audio features.
        static string evPath; static int evCount;
        void HookPlayLog()
        {
            evPath = Path.Combine(dir, "playlog_events.txt");
            File.WriteAllText(evPath, "# seconds-since-start <TAB> source <TAB> event   (ADD=PlayLog.Add, LOG=GameLog.AddToPlayLog, CUR=GameLog.CurrentPlayToString result)\n");
            HookOne("Axis.PlayLog", "Add", new Type[] { typeof(string) }, "PlayLogAdd_Post");
            HookOne("Axis.GameLog", "AddToPlayLog", new Type[] { typeof(string) }, "GameLogAdd_Post");
            HookOne("Axis.GameLog", "CurrentPlayToString", new Type[0], "GameLogCur_Post");
        }
        void HookOne(string type, string method, Type[] args, string postName)
        {
            string msg;
            try
            {
                Type t = FindType(type);
                MethodInfo m = t == null ? null : t.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, args, null);
                MethodInfo post = typeof(ScoreBug).GetMethod(postName, BindingFlags.NonPublic | BindingFlags.Static);
                if (m == null || post == null) msg = "not found: " + type + "." + method;
                else
                {
                    new HarmonyLib.Harmony("hazen.mymod.scorebug.playlog." + method).Patch(m, null, new HarmonyLib.HarmonyMethod(post));
                    msg = "hooked " + type + "." + method;
                }
            }
            catch (Exception e) { msg = "FAILED " + type + "." + method + ": " + e.Message; }
            Logger.LogInfo("SCOREBUG playlog: " + msg);
            try { File.AppendAllText(evPath, "# " + msg + "\n"); } catch { }
        }
        static void EvWrite(string src, string text)
        {
            try
            {
                if (evCount >= 20000 || text == null) return;
                evCount++;
                File.AppendAllText(evPath, Time.realtimeSinceStartup.ToString("F1", CultureInfo.InvariantCulture) + "\t" + src + "\t" + text.Replace("\n", " | ") + "\n");
            }
            catch { }
        }
        static void PlayLogAdd_Post(string newEvent) { EvWrite("ADD", newEvent); }

        // the game's own crowd reactions (CrowdAudio.PlayCrowdCheer / PlayCrowdDisappointed): when one plays during a play, the plugin's crowd stays quiet for that play
        static float sfxNativeCrowdAt = -99f; static string sfxNativeCrowdKind = "";
        static void CrowdCheer_Post() { sfxNativeCrowdAt = Time.realtimeSinceStartup; sfxNativeCrowdKind = "cheer"; }
        static void CrowdDisappointed_Post() { sfxNativeCrowdAt = Time.realtimeSinceStartup; sfxNativeCrowdKind = "disappointed"; }
        void HookCrowd()
        {
            Type t = FindTypeAny("CrowdAudio"); if (t == null) { Logger.LogWarning("SCOREBUG crowd: CrowdAudio class not found - cannot tell when the game's own crowd reacts"); return; }
            foreach (string m in new[] { "PlayCrowdCheer", "PlayCrowdDisappointed" })
            {
                try
                {
                    MethodInfo mi = t.GetMethod(m, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    MethodInfo post = typeof(ScoreBug).GetMethod(m == "PlayCrowdCheer" ? "CrowdCheer_Post" : "CrowdDisappointed_Post", BindingFlags.NonPublic | BindingFlags.Static);
                    if (mi == null || post == null) { Logger.LogWarning("SCOREBUG crowd: could not hook " + m); continue; }
                    new HarmonyLib.Harmony("hazen.mymod.scorebug.crowd." + m).Patch(mi, null, new HarmonyLib.HarmonyMethod(post));
                    Logger.LogInfo("SCOREBUG crowd: hooked CrowdAudio." + m);
                }
                catch (Exception e) { Logger.LogWarning("SCOREBUG crowd: hook " + m + " failed: " + e.Message); }
            }
        }
        // ---- away big catches: the crowd reacts at the instant the catch is made (BallManager.DetermineSuccessfulCatch), judged by how far the pass was thrown (BallManager.Throw passDistance)
        static bool catchTrackOn; static Vector2 catchTrackStart; static float catchTrackBase; static float catchAir = -1f, catchPendAt = -1f, catchStartAt; static string catchPendCat = ""; static bool catchFiredThisPlay; static int catchLogs;
        static int catchAx; static float catchLos, catchAxThrow; static int catchSign = 1;
        static void Throw_Pre(float __1) { catchAir = __1; catchFiredThisPlay = false; catchTrackOn = false; try { if (selfInst != null) selfInst.CatchCalib(); } catch { } }
        static void Catch_Post(object __0, bool __result)
        {
            try
            {
                if (!__result || selfInst == null || !selfInst.paCatchOn) return;
                float now = Time.realtimeSinceStartup; int O = selfInst.SfxBall(); if (O == 0) O = selfInst.sfxOffAtSnap;      // the live possession flags (paOff is only set after the play)
                // air yards = how far downfield of the line of scrimmage the ball is at the instant of the catch (measured from the ball's own position, so nothing after the catch can count); when the field axis is not known the throw distance is used
                float airLos = float.NaN; try { Vector2 bp; float gy; if (selfInst.BallXZ(out bp) && selfInst.CatchGain(bp, out gy)) airLos = Math.Abs(gy); } catch { }
                float throwDist = catchAir; if (!float.IsNaN(airLos)) catchAir = airLos;
                if (catchLogs++ < 30) selfInst.PaLog("catch: air " + catchAir.ToString("F1", CultureInfo.InvariantCulture) + " (" + (float.IsNaN(airLos) ? "throw distance, field axis unknown" : "ball at the catch, " + airLos.ToString("F1", CultureInfo.InvariantCulture) + " yd from the line; throw distance was " + throwDist.ToString("F1", CultureInfo.InvariantCulture)) + "), offense " + O);
                if (O != 2 || sfxAwayBig == "off" || catchFiredThisPlay) return;
                float need = sfxAwayBigYards >= 0f ? sfxAwayBigYards : 20f;      // only the air yards count: a catch that is 20+ yards through the air, at the instant of the catch - never mid-run, never after the play
                if (catchAir < need) return;
                catchFiredThisPlay = true; catchStartAt = now; catchPendCat = sfxAwayBig == "positive" ? "crowd_positive" : "crowd_negative"; catchPendAt = now + 0.15f;     // a short beat: an interception by the home team gets the game's own cheer, which cancels this
            }
            catch { }
        }
        // ---- the after-play camera / popup: CameraMovement.SetAfterPlayPlayerTarget() picks the player the camera and the "EVENT - NAME" popup follow. After a turnover (or return touchdown) that must be the player
        // the game gave "INTERCEPTION" / "FUMBLE RECOVERY" (or the Touchdown celebration), not one of the others celebrating around him.
        static object camFocus;
        static object CamFindFocus()
        {
            if (selfInst == null || !celebFocusOn) return null;
            object td = null;
            foreach (object p in selfInst.CelebPlayers())
            {
                try
                {
                    object cm = XGet(p, "celebrations"); if (cm == null) continue; string cat = Convert.ToString(selfInst.XCall(cm, "GetCelebrationCategory")); if (cat == "None") continue;
                    string ev = Convert.ToString(selfInst.XCall(cm, "GetCelebrationEvent"));
                    if (string.Equals(ev, "INTERCEPTION", StringComparison.OrdinalIgnoreCase) || string.Equals(ev, "FUMBLE RECOVERY", StringComparison.OrdinalIgnoreCase)) return p;
                    if (cat == "Touchdown" && td == null) td = p;
                }
                catch { }
            }
            return td;
        }
        static bool celebFocusOn = true; static int camLogs;
        static void CamTarget_Pre(object __instance)
        {
            try
            {
                object f = CamFindFocus(); camFocus = f; if (f == null) return;
                System.Collections.IList lst = XGet(__instance, "celebratingPlayers") as System.Collections.IList;
                if (lst != null) { int before = lst.Count; lst.Clear(); lst.Add(f); if (camLogs++ < 20 && selfInst != null) selfInst.PaLog("camera: after-play target limited to " + selfInst.CelebName(f) + " (" + before + " were celebrating)"); }
            }
            catch { }
        }
        static void CamTarget_Post(object __instance, ref object __result)
        {
            try
            {
                if (camFocus == null) return;
                if (__result != camFocus) { if (camLogs++ < 20 && selfInst != null) selfInst.PaLog("camera: after-play target was " + (__result == null ? "none" : selfInst.CelebName(__result)) + " - changed to " + selfInst.CelebName(camFocus)); __result = camFocus; }
                Component c = camFocus as Component; FieldInfo ft = __instance.GetType().GetField("afterPlayFaceTarget", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (ft != null && c != null) ft.SetValue(__instance, c.transform);
            }
            catch { }
        }
        void HookCamera()
        {
            Type t = FindTypeAny("CameraMovement"); if (t == null) { Logger.LogWarning("SCOREBUG camera: CameraMovement not found"); return; }
            MethodInfo m = t.GetMethod("SetAfterPlayPlayerTarget", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance); if (m == null) { Logger.LogWarning("SCOREBUG camera: SetAfterPlayPlayerTarget not found"); return; }
            HarmonyLib.Harmony hm = new HarmonyLib.Harmony("hazen.mymod.scorebug.camera");
            try { hm.Patch(m, new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("CamTarget_Pre", BindingFlags.NonPublic | BindingFlags.Static))); Logger.LogInfo("SCOREBUG camera: hooked SetAfterPlayPlayerTarget (prefix)"); } catch (Exception e) { Logger.LogWarning("SCOREBUG camera prefix failed: " + e.Message); }
            try { hm.Patch(m, null, new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("CamTarget_Post", BindingFlags.NonPublic | BindingFlags.Static))); Logger.LogInfo("SCOREBUG camera: hooked SetAfterPlayPlayerTarget (postfix)"); } catch (Exception e) { Logger.LogWarning("SCOREBUG camera postfix failed: " + e.Message); }
            try { MethodInfo u = t.GetMethod("Update", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null); if (u != null) { hm.Patch(u, null, new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("CamUpdate_Post", BindingFlags.NonPublic | BindingFlags.Static))); Logger.LogInfo("SCOREBUG camera: hooked Update"); } } catch (Exception e) { Logger.LogWarning("SCOREBUG camera update hook failed: " + e.Message); }
            try { MethodInfo g = t.GetMethod("GetCameraTargetPosition", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null); if (g != null) { hm.Patch(g, null, new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("CamPos_Post", BindingFlags.NonPublic | BindingFlags.Static))); Logger.LogInfo("SCOREBUG camera: hooked GetCameraTargetPosition"); } } catch (Exception e) { Logger.LogWarning("SCOREBUG camera position hook failed: " + e.Message); }
        }
        // ---- cam_anchor_50 1: the broadcast (Normal) camera keeps looking at the 50-yard line instead of following the ball up and down the field. The long axis is worked out from the camera target and the line of scrimmage (the ball's world coordinate; 0 = the 50)
        static bool camSideSeen, camCoachSeen; static bool camAnchor = false; static int camAx; static int camPosLogs; static float camLastLog;
        // The game's own on-screen label says which view is active ("BROADCAST VIEW" / "CUSTOM VIEW"): that label is the only reliable way to tell the two apart. Only the broadcast view is anchored.
        // Anchoring = the camera's POSITION is pinned to the 50 (same height / distance from the sideline as the game puts it) while it keeps LOOKING at the ball, so it pans by itself as the play moves.
        static float camWhyAt; static int camWhyLogs; static int camVoteX, camVoteZ; static object camInst; static int camApplyLogs; static int camView; static float camViewScanAt; static Vector3 camAim; static float camAimAt; static Quaternion camRot; static bool camRotOn;
        static Component camLabel; static float camLabelFindAt;
        static void CamViewScan()
        {
            float now = Time.realtimeSinceStartup; if (!refInMatch || now - camViewScanAt < 0.5f) return; camViewScanAt = now;
            string t = ""; try { if (camLabel != null && camLabel.gameObject != null && camLabel.gameObject.activeInHierarchy) t = SbTxtOf(camLabel).Trim().ToUpper(); } catch { camLabel = null; }
            int v = t == "BROADCAST VIEW" ? 1 : t == "CUSTOM VIEW" ? 2 : 0;
            if (v == 0 && now - camLabelFindAt > 6f)      // the label component is searched for only now and then, then remembered: a full search of all text objects is the expensive part
            {
                camLabelFindAt = now; camLabel = null;
                Type tt = FindTypeAny("TMP_Text"); if (tt == null) return;
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(tt))
                {
                    Component c = o as Component; if (c == null || !c.gameObject.scene.IsValid() || !c.gameObject.activeInHierarchy) continue;
                    string x = SbTxtOf(c).Trim().ToUpper(); if (x == "BROADCAST VIEW" || x == "CUSTOM VIEW") { camLabel = c; v = x == "BROADCAST VIEW" ? 1 : 2; break; }
                }
            }
            if (v != 0 && v != camView) { camView = v; camRotOn = false; if (selfInst != null) selfInst.PaLog("camera: the game shows '" + (v == 1 ? "BROADCAST VIEW" : "CUSTOM VIEW") + "' - the 50-yard anchor is " + (v == 1 && camAnchor ? "ON" : "off") + " for this view"); }
        }
        // what the game wants to look at (it follows the ball)
        static void CamPos_Post(object __instance, ref Vector3 __result)
        {
            try
            {
                if (selfInst == null || !camAnchor) return;
                object ct = XGet(__instance, "cameraType"); if (ct == null || ct.ToString() != "Normal") return;
                camAim = __result; camAimAt = Time.realtimeSinceStartup;
                camInst = __instance;
                { object mm = AnStatic("MatchManager", "instance"); float los = mm == null ? 0f : PfdF(XGet(mm, "ballOn"));      // which floor coordinate runs along the field: every sample votes, the majority decides (a single sample is not trusted)
                  if (Math.Abs(los) >= 6f) { float dx = Math.Abs(__result.x - los), dz = Math.Abs(__result.z - los); if (Math.Abs(dx - dz) > 3f) { if (dx < dz) camVoteX++; else camVoteZ++; if (camVoteX + camVoteZ >= 6) { int na = camVoteX > camVoteZ ? 1 : 3; if (na != camAx) { camAx = na; selfInst.PaLog("camera: field long axis for the 50-yard anchor = " + (camAx == 1 ? "x" : "z") + " (votes x " + camVoteX + ", z " + camVoteZ + ")"); } } } } }
            }
            catch { }
        }
        // after the game has placed the camera for this frame: slide it to the 50 and turn it to the ball
        static void CamUpdate_Post(object __instance) { camInst = __instance; CamApply(__instance, "Update"); }
        // cam_anchor_snap 1: when the broadcast camera takes over again (after every play) its position, turn and zoom are SET at once instead of easing in from the game's own values - that easing was the "zoom in before the snap"
        // cam_anchor_lock 1: the camera's distance / height from the field are fixed (taken once from a normal pre-snap view, or cam_anchor_dist N = that distance in game units) instead of following the game's own in / out moves
        // cam_fg_behind 1: field goals and extra points are filmed from behind the uprights (cam_fg_back = units behind the end line, cam_fg_height, cam_fg_zoom = yards across at the kicker, cam_fg_x, cam_fg_end = end line)
        static bool camSnap = true, camSnapNow = true, camLock = true, camFgBehind = true, camFgMode, camFgAimSet; static float camLockDist = 0f, camLatchX = float.NaN, camLatchY, camFgBack = 7f, camFgHeight = 4f, camFgZoom = 30f, camFgX = 0f, camFgEnd = 28.8f, camFgSign = 1f; static Vector3 camFgAim, camFgSmooth; static bool camFgFlew, camFgFollow = true; static float camFgFollowSpeed = 5f; static int camFgLogs;
        static bool camPlayEnded, camPrevAct; static int camEndLogs; static float camAirStart, camAirBlend = 0.5f; static bool camKickLock = true; static bool camAirLock = true; static float camAirLogUntil, camAirLogAt; static bool camPreSnap = true; static float camPreLogAt; static int camPreLogs; static bool camAirSeen; static int camAirLogs; static float camAnchorSpeed = 0.6f, camAnchorSpeedAir = 1f; static bool camApplyOn = true; static float camAnchorHeight = 8f, camAnchorBack = 16f, camAnchorZoom = 30f, camAnchorPitch = 0f, camAnchorFovMin = 10f; static bool camPitchBall; static object camCam; static PropertyInfo camFovP; static float camFovOrig = -1f, camFovNow = -1f;
        // the camera's field of view (a telephoto lens from far away is what makes the press-box look): zoom = how many yards of the field fit from the top to the bottom of the picture at the ball, the field of view follows the ball's distance
        static void CamFovSet(Transform tr, float want, bool snap = false)
        {
            try
            {
                if (camCam == null) { Type ctp = FindTypeAny("Camera"); MethodInfo gc = ctp == null ? null : tr.GetType().GetMethod("GetComponent", new Type[] { typeof(Type) }); camCam = gc == null ? null : gc.Invoke(tr, new object[] { ctp }); camFovP = camCam == null ? null : camCam.GetType().GetProperty("fieldOfView"); }
                if (camCam == null || camFovP == null) return;
                float cur = (float)camFovP.GetValue(camCam, null);
                if (want <= 0f) { if (camFovOrig > 0f && Math.Abs(cur - camFovOrig) > 0.01f) camFovP.SetValue(camCam, camFovOrig, null); camFovOrig = -1f; camFovNow = -1f; return; }
                if (camFovOrig < 0f) { camFovOrig = cur; camFovNow = (camSnapNow || snap) ? want : cur; }
                if (snap) camFovNow = want; else camFovNow += (want - camFovNow) * (1f - (float)Math.Exp(-4.0 * camAnchorSpeed * Time.deltaTime));
                camFovP.SetValue(camCam, camFovNow, null);
            }
            catch { }
        } static float camDiagAt; static int camDiagLogs;
        // diagnostics only: what the game says about the camera, so that the two views can be told apart for sure (nothing is moved)
        static string CamF(float v) { return v.ToString("F1", CultureInfo.InvariantCulture); }
        static string CamV(object o) { if (!(o is Vector3)) return "?"; Vector3 v = (Vector3)o; return "(" + CamF(v.x) + ", " + CamF(v.y) + ", " + CamF(v.z) + ")"; }
        static void CamDiag(object inst)
        {
            try
            {
                float now = Time.realtimeSinceStartup; if (!refInMatch || !camAnchor || camDiagLogs >= 80 || now - camDiagAt < 2f) return; camDiagAt = now; camDiagLogs++;
                CamViewScan();
                object tr = XGet(inst, "trans"); object pos = tr == null ? null : XGet(tr, "position"); object fw = tr == null ? null : XGet(tr, "forward");
                object ct = XGet(inst, "cameraType"), cv = XGet(inst, "userPrefersCoachView"), cd = XGet(inst, "cameraDirection");
                object cm = null; try { cm = selfInst.XCall(inst, "DoesUserPreferCoachModeView"); } catch { }
                object mm = AnStatic("MatchManager", "instance"); float los = mm == null ? 0f : PfdF(XGet(mm, "ballOn")); Vector2 bp; bool hb = selfInst.BallXZ(out bp);
                selfInst.PaLog("camera diag: label " + (camView == 1 ? "BROADCAST" : camView == 2 ? "CUSTOM" : "?") + ", type " + ct + ", prefersCoach " + cv + "/" + cm + ", direction " + cd + ", position " + CamV(pos) + ", forward " + CamV(fw) + ", target " + CamV(XGet(inst, "target")) + ", destination " + CamV(XGet(inst, "destination")) + ", ballOn " + CamF(los) + ", ball " + (hb ? "(" + CamF(bp.x) + ", " + CamF(bp.y) + ")" : "?") + ", phase " + (MusFlag("IsPlayOver") ? "over" : "live"));
            }
            catch { }
        }
        // What the diagnostics showed: the sideline BROADCAST view is the camera type "Coach" (userPrefersCoachView true); the behind-the-offense CUSTOM view is type "Normal" (userPrefersCoachView false). In the broadcast view the camera
        // sits on the sideline at a fixed distance (x about -14.5) and slides along the field (z) with the ball. Anchoring = z pinned to 0 (the 50) while the camera keeps looking at the game's own target (the ball).
        // Keep track of the interpolated camera z position across frames for smooth gliding
        static float playAnchorZ = 0f;
        static bool lockedThisPlay = false; static float camLastRunAt, camLastLos, camLoggedAnchor = 999f;
        static Vector3 lastAimPos = Vector3.zero;
        static bool wasStationary = true;
        static Vector3 smoothCamPos = Vector3.zero;
        static Vector3 smoothAimPos = Vector3.zero;
        static bool initCamPos = false;

        // field goal / extra point from behind the uprights: the camera stands centred behind the end line, looks at the kicking spot (fixed for the play, so the kick flies through the picture), the zoom is set by the distance
        static void CamFgApply(Transform tr, Vector3 rawTarget)
        {
            object mm = AnStatic("MatchManager", "instance"); float los = mm == null ? rawTarget.z : PfdF(XGet(mm, "ballOn"));
            if (Math.Abs(los) < 0.5f) los = rawTarget.z;
            if (!camFgAimSet)
            {
                camFgSign = los >= 0f ? 1f : -1f; camFgAim = new Vector3(rawTarget.x, 1.2f, los); camFgAimSet = true; camFgSmooth = camFgAim; camFgFlew = false;
                if (camFgLogs++ < 40) selfInst.PaLog("camera anchor: behind the posts at z " + CamF(camFgSign * (camFgEnd + camFgBack)) + ", height " + CamF(camFgHeight) + ", looking at the kicking spot (" + CamF(camFgAim.x) + ", " + CamF(camFgAim.z) + ")");
            }
            Vector3 pos = new Vector3(camFgX, camFgHeight, camFgSign * (camFgEnd + camFgBack));
            // v1.29.82 cam_fg_follow: once the kick is in the air the camera (still standing behind the posts) turns to follow the ball; before the kick the view is fixed on the kicking spot, and when the ball comes down the view holds where it was
            if (camFgFollow)
            {
                try
                {
                    object bmo = AnStatic("BallManager", "instance"); Transform bt = bmo == null ? null : XGet(bmo, "trans") as Transform;
                    if (bt != null && bt.position.y > 1.8f)
                    {
                        if (!camFgFlew) { camFgFlew = true; if (camFgLogs++ < 40) selfInst.PaLog("camera anchor: kick in the air - camera follows the ball from behind the posts"); }
                        Vector3 bp = bt.position;
                        camFgSmooth = Vector3.Lerp(camFgSmooth, bp, 1f - (float)Math.Exp(-Math.Max(0.5f, camFgFollowSpeed) * Time.deltaTime));
                    }
                }
                catch { }
            }
            Vector3 d0 = new Vector3(camFgAim.x - pos.x, camFgAim.y - pos.y, camFgAim.z - pos.z);      // the zoom stays set by the distance to the kicking spot
            Vector3 aimUse = camFgFollow && camFgFlew ? camFgSmooth : camFgAim;
            Vector3 d = new Vector3(aimUse.x - pos.x, aimUse.y - pos.y, aimUse.z - pos.z);
            if (d.sqrMagnitude < 0.01f || d0.sqrMagnitude < 0.01f) return;
            tr.position = pos; Quaternion q = Quaternion.LookRotation(d); tr.rotation = q; camRot = q; camRotOn = true; smoothCamPos = pos;
            float dist = (float)Math.Sqrt(d0.sqrMagnitude);
            float fov = Math.Max(6f, Math.Min(55f, 2f * (float)Math.Atan(camFgZoom / 2.08f / 2f / Math.Max(dist, 1f)) * 57.29578f));
            CamFovSet(tr, fov, true);
        }

        static void CamApply(object inst, string where)
        {
            try
            {
                Transform tr = inst == null ? null : XGet(inst, "trans") as Transform;
                if (selfInst == null || !camAnchor || inst == null || !refInMatch) 
                { 
                    if (!refInMatch) { camLatchX = float.NaN; camFgMode = false; camFgAimSet = false; }
                    camRotOn = false; 
                    initCamPos = false;
                    if (tr != null && camFovOrig > 0f) CamFovSet(tr, 0f); 
                    return; 
                }
                
                object ct = XGet(inst, "cameraType"); 
                object pc = XGet(inst, "userPrefersCoachView");
                
                if (ct == null || ct.ToString() != "Coach" || !(pc is bool) || !(bool)pc) 
                { 
                    camRotOn = false; 
                    initCamPos = false;
                    if (tr != null && camFovOrig > 0f) CamFovSet(tr, 0f); 
                    return; 
                }
                
                if (tr == null) return;
                
                object tg = XGet(inst, "target"); 
                if (!(tg is Vector3)) { camRotOn = false; return; }
                
                Vector3 rawTarget = (Vector3)tg;

                // field goal / extra point: filmed from behind the uprights (position, turn and zoom are set outright; nothing eases in)
                bool fgNow = camFgBehind && MusFlag("IsFG");
                if (fgNow != camFgMode)
                {
                    camFgMode = fgNow; camFgAimSet = false; initCamPos = false; camRotOn = false; lockedThisPlay = false; wasStationary = true;
                    if (camFgLogs++ < 40) selfInst.PaLog("camera anchor: " + (fgNow ? "field goal / extra point - camera behind the posts" : "kick over - back to the sideline camera") + " (camera type " + ct + ")");
                }
                if (camFgMode) { CamFgApply(tr, rawTarget); return; }
                
                // Try to grab the live ball position so we follow the ball in the air instead of snapping to the ground target circle
                Vector3 liveBallPos = rawTarget;
                bool ballInAir = false;
                try
                {
                    object bmo = AnStatic("BallManager", "instance"); Transform bt0 = bmo == null ? null : XGet(bmo, "trans") as Transform;      // the real ball (BallManager.trans): MatchManager has no ball field, so the ball was never seen in the air before
                    if (bt0 != null) { liveBallPos = bt0.position; if (liveBallPos.y > 1.8f) ballInAir = true; }
                    object mm = bt0 == null ? AnStatic("MatchManager", "instance") : null;
                    if (mm != null)
                    {
                        object ballObj = XGet(mm, "ball") ?? XGet(mm, "football");
                        if (ballObj != null)
                        {
                            Transform ballTr = (ballObj as Component)?.transform ?? XGet(ballObj, "transform") as Transform;
                            if (ballTr != null)
                            {
                                liveBallPos = ballTr.position;
                                if (liveBallPos.y > 1.8f) ballInAir = true;
                            }
                        }
                    }
                }
                catch { }

                if (ballInAir != camAirSeen) { camAirSeen = ballInAir; if (ballInAir) { camAirLogUntil = Time.realtimeSinceStartup + 1.6f; camAirStart = Time.realtimeSinceStartup; } if (camAirLogs++ < 12) selfInst.PaLog("camera anchor: ball " + (ballInAir ? "in the air (speed x" + CamF(camAnchorSpeed * camAnchorSpeedAir) + ")" : "on the ground (speed x" + CamF(camAnchorSpeed) + ")") + ", height " + CamF(liveBallPos.y)); }
                camSnapNow = camSnap && !ballInAir;      // the cut-in only happens with the ball on the ground (before the snap / kick / punt); with the ball in the air the camera eases and follows it as before
                Vector3 aim = liveBallPos;
                // v1.29.79 cam_anchor_air_blend: the ground -> air camera settings (aim height, follow / turn / move rates) used to switch in one frame the moment the ball left the ground; they now slide over this many seconds so the camera flows into the arc. 0 = old hard switch
                float ab = 0f; if (ballInAir) { ab = camAirBlend <= 0.01f ? 1f : Math.Min(1f, (Time.realtimeSinceStartup - camAirStart) / camAirBlend); ab = ab * ab * (3f - 2f * ab); }
                aim.y = ballInAir ? Math.Max(0.5f, 0.5f + (liveBallPos.y * 0.5f - 0.5f) * ab) : 0.5f;

                bool justInit = false;
                if (!initCamPos)
                {
                    smoothCamPos = tr.position;
                    smoothAimPos = aim;
                    initCamPos = true; justInit = true;
                }

                float zLimit = 20f * 0.48f; // 30-yard line boundary (~9.6 units)
                float frameMovement = Vector3.Distance(rawTarget, lastAimPos);
                // a new play always gets a fresh anchor: the old rule (only a ball jump of 8+ units unlocks it) left the camera on the previous play's side anchor whenever the next line of scrimmage was close to the last one
                {
                    float nowA = Time.realtimeSinceStartup; object mmA = AnStatic("MatchManager", "instance"); float losA = mmA == null ? 0f : PfdF(XGet(mmA, "ballOn"));
                    bool gap = nowA - camLastRunAt > 1f;      // the camera was in another mode (after-play, kick view...) since the last frame
                    if (gap) { camPlayEnded = false; camPrevAct = false; }      // v1.29.81: the camera was in another mode (the between-plays shot) and is back: the next play sets up fresh
                    if (lockedThisPlay && gap) { lockedThisPlay = false; wasStationary = true; }      // v1.29.82b: a change of the line of scrimmage no longer unlocks - on a touchback / catch it came a moment BEFORE the play-over flag and picked a new up-cam spot at the very end of the play      // (the line of scrimmage moving at the whistle no longer unlocks)
                    camLastRunAt = nowA; camLastLos = losA;
                }

                // v1.29.80: the up-cam spot is fixed for the whole live play. The game's camera target jumps (e.g. to the receiver) the instant a pass is thrown; that 8+ unit "teleport" used to unlock the play and pick a new up-cam from wherever the target was, and reset the camera position to the game's
                bool actLive = MusFlag("IsPlayActive") || ballInAir;
                // v1.29.81: from the moment the play ends until the game's between-plays shot takes over (or the next play is chosen) the up-cam spot, the camera position and the aim are left alone: no new spot is picked from the tackle / landing spot and nothing is cut
                if (camPrevAct && !actLive) { camPlayEnded = true; if (camEndLogs++ < 40) selfInst.PaLog("camera anchor: play over - up-cam stays at z " + CamF(playAnchorZ) + " until the between-plays shot / next play"); }
                camPrevAct = actLive;
                if (camPlayEnded && !actLive && !MusFlag("IsPlayOver")) { camPlayEnded = false; lockedThisPlay = false; if (camEndLogs++ < 40) selfInst.PaLog("camera anchor: next play chosen - up-cam picked fresh"); }
                if (frameMovement > 8.0f && actLive) { if (camApplyLogs++ < 60) selfInst.PaLog("camera anchor: game target jumped " + CamF(frameMovement) + " units mid-play - up-cam stays at z " + CamF(playAnchorZ)); }
                // If the ball teleports across the field (play ended / resetting to new line of scrimmage), unlock and snap
                if (frameMovement > 8.0f && !actLive && !camPlayEnded)
                {
                    lockedThisPlay = false;
                    smoothCamPos = tr.position;
                    smoothAimPos = aim; justInit = !ballInAir;
                }

                bool isStationary = frameMovement < 0.002f;

                if (!lockedThisPlay)
                {
                    if (rawTarget.z >= -zLimit && rawTarget.z <= zLimit)
                    {
                        playAnchorZ = 0f; // Midfield anchor
                    }
                    else
                    {
                        playAnchorZ = rawTarget.z < 0f ? -zLimit : zLimit; // Red zone 30-yard anchor
                    }

                    if (Math.Abs(playAnchorZ - camLoggedAnchor) > 0.01f) { camLoggedAnchor = playAnchorZ; if (camApplyLogs++ < 60) selfInst.PaLog("camera anchor: camera held at z " + CamF(playAnchorZ) + " for this play (ball at z " + CamF(rawTarget.z) + ")"); }
                    if (actLive)      // the play is live: the up-cam spot is locked until it ends
                    {
                        lockedThisPlay = true;
                    }
                }

                wasStationary = isStationary;
                lastAimPos = rawTarget;

                // Smoothly track the aim point so passes/kicks don't whip the camera around
                float spd = camAnchorSpeed * (1f + (camAnchorSpeedAir - 1f) * ab);      // cam_anchor_speed / cam_anchor_speed_air scale every camera rate below (smaller = slower, heavier camera)
                float aimLerpSpeed = (8.0f + (3.5f - 8.0f) * ab) * spd;
                smoothAimPos = Vector3.Lerp(smoothAimPos, aim, 1f - (float)Math.Exp(-aimLerpSpeed * Time.deltaTime));
                // v1.29.75b: "before the snap" = the game says the play is not live (IsPlayActive false: the gap after a play, the huddle, the line-up). The old test (the ball target had not moved) went wrong when the game slid its target to the new spot - that looked like a play starting
                bool preSnap = camPreSnap && camSnap && !ballInAir && !camPlayEnded && !MusFlag("IsPlayActive") && !float.IsNaN(camLatchX) && (camKickLock || (!MusFlag("IsKickoff") && !MusFlag("IsPunt")));
                if (preSnap) smoothAimPos = aim;

                Vector3 p = smoothCamPos;
                p.z = playAnchorZ;

                object dst = XGet(inst, "destination");      
                if (dst is Vector3 && (camAnchorHeight != 0f || camAnchorBack != 0f)) 
                { 
                    Vector3 dv = (Vector3)dst; 
                    if (Math.Abs(dv.x) > 3f) 
                    { 
                        float ax = Math.Abs(dv.x), ay = dv.y;
                        if (camLock && (!ballInAir || camAirLock) && (camKickLock || (!MusFlag("IsKickoff") && !MusFlag("IsPunt"))))      // (v1.29.76 cam_anchor_air_lock 1: the latched distance and height also hold while the ball is in the air of an ordinary play - before, they were dropped the moment the ball left the ground and the camera slid to the game's own distance) the lock only holds on the ground in an ordinary play: with the ball in the air (passes, kicks, punts) and on kickoffs / punts the camera follows the game as before
                        {
                            if (camLockDist > 0f) ax = camLockDist;      // cam_anchor_dist: the distance you asked for
                            else
                            {
                                // the first ordinary pre-snap view of the match fixes the distance and height; the game's own in / out moves (pre-snap, runner, pass views) no longer move the camera
                                if (float.IsNaN(camLatchX) && isStationary && !MusFlag("IsKickoff") && !MusFlag("IsPunt")) { camLatchX = ax; camLatchY = ay; if (camFgLogs++ < 40) selfInst.PaLog("camera anchor: camera distance fixed at " + CamF(ax) + ", height " + CamF(ay) + " (from the game's pre-snap view; cam_anchor_dist N sets it by hand)"); }
                                if (!float.IsNaN(camLatchX)) { ax = camLatchX; ay = camLatchY; }
                            }
                        }
                        p.x = (dv.x < 0f ? -1f : 1f) * (ax + camAnchorBack); 
                        p.y = ay + camAnchorHeight; 
                    } 
                }
                
                if (camAnchorPitch > 0f && Math.Abs(p.x) > 3f) 
                { 
                    float run = camPitchBall ? (float)Math.Sqrt((smoothAimPos.x - p.x) * (smoothAimPos.x - p.x) + (smoothAimPos.z - p.z) * (smoothAimPos.z - p.z)) : Math.Abs(p.x); 
                    p.y = smoothAimPos.y + run * (float)Math.Tan(Math.Min(camAnchorPitch, 80f) / 57.29578f) + camAnchorHeight; 
                }   
                
                // Much slower, heavier broadcast camera movement (2.2f instead of 6.0f)
                // cam_anchor_presnap 1 (v1.29.75): before the snap (ordinary play, ball on the ground, distance already latched) the camera is CUT to its spot and the zoom is SET, never eased - the easing toward the anchor / the ball's new spot was the visible pre-play zoom
                if (preSnap) smoothCamPos = p;
                if (justInit && camSnapNow) smoothCamPos = p;      // the camera takes over at its spot at once
                float posLerpSpeed = (2.5f + (1.8f - 2.5f) * ab) * spd;
                float posK = 1f - (float)Math.Exp(-posLerpSpeed * Time.deltaTime);
                smoothCamPos = Vector3.Lerp(smoothCamPos, p, posK);
                tr.position = smoothCamPos;

                Vector3 d = new Vector3(smoothAimPos.x - smoothCamPos.x, smoothAimPos.y - smoothCamPos.y, smoothAimPos.z - smoothCamPos.z);
                float distNow = (float)Math.Sqrt(d.sqrMagnitude); 
                float fovWant = camAnchorZoom > 0f ? Math.Max(camAnchorFovMin, Math.Min(50f, 2f * (float)Math.Atan(camAnchorZoom / 2.08f / 2f / Math.Max(distNow, 1f)) * 57.29578f)) : 0f;
                
                if (camApplyLogs < 10 && where == "Update") { camApplyLogs++; selfInst.PaLog("camera anchor: broadcast view..."); }
                
                if (d.sqrMagnitude < 0.01f) return;
                Quaternion want = Quaternion.LookRotation(d);
                if (!camRotOn) { camRot = camSnapNow ? want : tr.rotation; camRotOn = true; }
                
                // Slower rotation panning while in the air so it glides with the ball
                float rotSpeed = (4.5f + (2.5f - 4.5f) * ab) * spd;
                float rotK = 1f - (float)Math.Exp(-rotSpeed * Time.deltaTime);
                camRot = preSnap ? want : Quaternion.Slerp(camRot, want, rotK);
                tr.rotation = camRot;
                
                if (camAnchorZoom > 0f) CamFovSet(tr, fovWant, preSnap);
                else if (camFovOrig > 0f) CamFovSet(tr, 0f);
                if (Time.realtimeSinceStartup < camAirLogUntil && Time.realtimeSinceStartup - camAirLogAt > 0.2f) { camAirLogAt = Time.realtimeSinceStartup; selfInst.PaLog("camera air: fov " + CamF(camFovNow) + " (want " + CamF(fovWant) + "), dist " + CamF(distNow) + ", cam " + CamV(smoothCamPos) + " -> " + CamV(p) + ", game destination " + CamV(XGet(inst, "destination")) + ", aim " + CamV(smoothAimPos) + ", locked " + (camLock && (!ballInAir || camAirLock) && !float.IsNaN(camLatchX))); }
                if (preSnap && camPreLogs < 60 && Time.realtimeSinceStartup - camPreLogAt > 0.4f) { camPreLogAt = Time.realtimeSinceStartup; camPreLogs++; selfInst.PaLog("camera presnap: over " + MusFlag("IsPlayOver") + " active " + MusFlag("IsPlayActive") + ", fov " + CamF(camFovNow) + " (want " + CamF(fovWant) + "), dist " + CamF(distNow) + ", cam " + CamV(smoothCamPos) + ", game destination " + CamV(XGet(inst, "destination")) + ", game target " + CamV(rawTarget)); }
            }
            catch { }
        }
        // ---- set_score <home> <away> (in scorebug.txt, applied once per change): sets the score during a game - the number only
        static string scoreSetReq = "", scoreSetDone = ""; static bool scoreSetBoot = true;
        void ScoreSetTick()
        {
            if (scoreSetBoot) { scoreSetBoot = false; scoreSetDone = scoreSetReq; if (scoreSetReq.Length > 0) PaLog("set_score: the line '" + scoreSetReq + "' was already in scorebug.txt when this match started, so it is NOT applied (that keeps old lines from resetting every game). To apply a score now: change the numbers and save while the match is running, or delete the line, save, then add it again."); return; }      // a line left in the file from before is not applied again at startup
            if (scoreSetReq.Length == 0) { scoreSetDone = ""; return; }      // the line was removed: adding it again later counts as a new request, even with the same numbers
            if (scoreSetReq == scoreSetDone) return; scoreSetDone = scoreSetReq;
            string[] w = scoreSetReq.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries); int hv, av;
            if (w.Length < 2 || !int.TryParse(w[0], out hv) || !int.TryParse(w[1], out av) || hv < 0 || av < 0) { PaLog("set_score: use  set_score <home> <away>  (e.g. set_score 14 7)"); return; }
            object mm = AnStatic("MatchManager", "instance"); if (mm == null) { PaLog("set_score: no game running"); return; }
            int set = 0; StringBuilder cand = new StringBuilder();
            for (Type t = mm.GetType(); t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    string n = f.Name.ToLowerInvariant(); if (n.IndexOf("score") < 0) continue; cand.Append(f.FieldType.Name + " " + f.Name + "=" + f.GetValue(mm) + "; ");
                    if (f.FieldType != typeof(int)) continue;
                    bool isH = n.IndexOf("home") >= 0 || n.IndexOf("team1") >= 0 || n.IndexOf("user") >= 0, isA = n.IndexOf("away") >= 0 || n.IndexOf("team2") >= 0 || n.IndexOf("comp") >= 0 || n.IndexOf("opp") >= 0;
                    if (isH == isA) continue; try { f.SetValue(mm, isH ? hv : av); set++; PaLog("set_score: " + f.Name + " = " + (isH ? hv : av)); } catch { }
                }
                foreach (PropertyInfo pr in t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    string n = pr.Name.ToLowerInvariant(); if (n.IndexOf("score") < 0 || pr.GetIndexParameters().Length != 0) continue; cand.Append(pr.PropertyType.Name + " " + pr.Name + "; ");
                    if (pr.PropertyType != typeof(int) || !pr.CanWrite) continue;
                    bool isH = n.IndexOf("home") >= 0 || n.IndexOf("team1") >= 0 || n.IndexOf("user") >= 0, isA = n.IndexOf("away") >= 0 || n.IndexOf("team2") >= 0 || n.IndexOf("comp") >= 0 || n.IndexOf("opp") >= 0;
                    if (isH == isA) continue; try { pr.SetValue(mm, isH ? hv : av, null); set++; PaLog("set_score: " + pr.Name + " = " + (isH ? hv : av)); } catch { }
                }
            }
            // the game's real score lives on its per-team stats object, not on MatchManager itself
            try { set += ScoreSetStats(mm, hv, av); } catch (Exception ex) { PaLog("set_score: stats search failed: " + ex.Message); }
            // the score bar's own numbers
            try
            {
                if (sbSc != null) foreach (KeyValuePair<string, int> kv in new[] { new KeyValuePair<string, int>("homeScore_Txt", hv), new KeyValuePair<string, int>("awayScore_Txt", av) })
                { Component c = XGet(sbSc, kv.Key) as Component; PropertyInfo tp = c == null ? null : c.GetType().GetProperty("text"); if (tp != null) { tp.SetValue(c, kv.Value.ToString(), null); set++; } }
            }
            catch { }
            PaLog("set_score: home " + hv + ", away " + av + " - " + set + " value(s) set" + (set <= 2 ? " (the game's own score field was not found; score members seen: " + (cand.Length == 0 ? "none" : cand.ToString()) + ")" : ""));
        }
        static readonly System.Text.RegularExpressions.Regex scoreMemberRx = new System.Text.RegularExpressions.Regex(@"^_?(m_)?(total)?(score|points|pts)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static bool ScoreStop(Type tt) { return tt == null || tt == typeof(object) || (tt.Namespace != null && tt.Namespace.StartsWith("UnityEngine")); }
        // walk the object graph below MatchManager (a few levels, a few list elements) and collect every object that has an int named score / points
        void ScoreWalk(object o, string path, int depth, List<KeyValuePair<string, object>> found, HashSet<object> seen)
        {
            if (o == null || depth > 3 || found.Count >= 16) return;
            Type t = o.GetType();
            if (t.IsPrimitive || t.IsEnum || t.IsValueType || o is string || o is UnityEngine.Object || o is Delegate || o is Type) return;
            if (!seen.Add(o)) return;
            System.Collections.IEnumerable en = o as System.Collections.IEnumerable;
            if (en != null) { int k = 0; foreach (object x in en) { if (k >= 6) break; ScoreWalk(x, path + "[" + k + "]", depth + 1, found, seen); k++; } return; }
            bool has = false;
            for (Type tt = t; !ScoreStop(tt); tt = tt.BaseType)
            {
                foreach (FieldInfo f in tt.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (f.FieldType == typeof(int)) { if (scoreMemberRx.IsMatch(f.Name)) has = true; continue; }
                    if (f.FieldType.IsPrimitive || f.FieldType.IsEnum || f.FieldType.IsValueType || f.FieldType == typeof(string)) continue;
                    object v; try { v = f.GetValue(o); } catch { continue; }
                    ScoreWalk(v, path + "." + f.Name, depth + 1, found, seen);
                }
                foreach (PropertyInfo p in tt.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (!p.CanRead || p.GetIndexParameters().Length != 0) continue;
                    if (p.PropertyType == typeof(int)) { if (scoreMemberRx.IsMatch(p.Name)) has = true; continue; }
                    if (p.PropertyType.IsPrimitive || p.PropertyType.IsEnum || p.PropertyType.IsValueType || p.PropertyType == typeof(string)) continue;
                    object v; try { v = p.GetValue(o, null); } catch { continue; }
                    ScoreWalk(v, path + "." + p.Name, depth + 1, found, seen);
                }
            }
            if (has) found.Add(new KeyValuePair<string, object>(path, o));
        }
        // the int score / points members of one object (field or property) with their current values
        List<KeyValuePair<MemberInfo, int>> ScoreMembers(object o)
        {
            List<KeyValuePair<MemberInfo, int>> r = new List<KeyValuePair<MemberInfo, int>>();
            for (Type tt = o.GetType(); !ScoreStop(tt); tt = tt.BaseType)
            {
                foreach (FieldInfo f in tt.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    if (f.FieldType == typeof(int) && scoreMemberRx.IsMatch(f.Name)) { try { r.Add(new KeyValuePair<MemberInfo, int>(f, (int)f.GetValue(o))); } catch { } }
                foreach (PropertyInfo p in tt.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    if (p.PropertyType == typeof(int) && p.CanRead && p.GetIndexParameters().Length == 0 && scoreMemberRx.IsMatch(p.Name)) { try { r.Add(new KeyValuePair<MemberInfo, int>(p, (int)p.GetValue(o, null))); } catch { } }
            }
            return r;
        }
        int ScoreSetStats(object mm, int hv, int av)
        {
            List<KeyValuePair<string, object>> found = new List<KeyValuePair<string, object>>(); HashSet<object> seen = new HashSet<object>();
            ScoreWalk(mm, "MatchManager", 0, found, seen);
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, object> kv in found) { sb.Append(kv.Key + " (" + kv.Value.GetType().Name + ":"); foreach (KeyValuePair<MemberInfo, int> m in ScoreMembers(kv.Value)) sb.Append(" " + m.Key.Name + "=" + m.Value); sb.Append(") ; "); }
            PaLog("set_score: " + found.Count + " object(s) with a score member below MatchManager: " + (found.Count == 0 ? "none" : sb.ToString()));
            // the per-team stats objects: types named ...GameStats / ...Score..., else anything with Team in its name
            List<KeyValuePair<string, object>> pick = found.FindAll(delegate (KeyValuePair<string, object> kv) { string tn = kv.Value.GetType().Name; return tn.IndexOf("GameStats", StringComparison.OrdinalIgnoreCase) >= 0 || tn.IndexOf("Score", StringComparison.OrdinalIgnoreCase) >= 0; });
            if (pick.Count == 0) pick = found.FindAll(delegate (KeyValuePair<string, object> kv) { return kv.Value.GetType().Name.IndexOf("Team", StringComparison.OrdinalIgnoreCase) >= 0; });
            int hb = MusScore("homeScore_Txt"), ab = MusScore("awayScore_Txt"), n = 0;
            for (int i = 0; i < pick.Count; i++)
            {
                string path = pick[i].Key; object o = pick[i].Value; string lp = path.ToLowerInvariant(), why = ""; int side = 0;
                List<KeyValuePair<MemberInfo, int>> sm = ScoreMembers(o); if (sm.Count == 0) continue;
                if (lp.IndexOf("home") >= 0) { side = 1; why = "its path says home"; } else if (lp.IndexOf("away") >= 0) { side = 2; why = "its path says away"; }
                if (side == 0) { object ih = XGet(o, "isHome"); if (ih is bool) { side = (bool)ih ? 1 : 2; why = "its isHome flag"; } }
                if (side == 0 && pick.Count == 2 && hb >= 0 && ab >= 0 && hb != ab) { int cv = sm[0].Value; if (cv == hb) { side = 1; why = "its score equals the bar's home score"; } else if (cv == ab) { side = 2; why = "its score equals the bar's away score"; } }
                if (side == 0) { side = i == 0 ? 1 : 2; why = "assumed from the order found (first = home)"; }
                MemberInfo target = sm[0].Key; foreach (KeyValuePair<MemberInfo, int> m in sm) if (string.Equals(m.Key.Name.TrimStart('_'), "score", StringComparison.OrdinalIgnoreCase)) { target = m.Key; break; }
                int val = side == 1 ? hv : av;
                try
                {
                    FieldInfo fi = target as FieldInfo; PropertyInfo pi = target as PropertyInfo;
                    if (fi != null) fi.SetValue(o, val); else if (pi != null && pi.CanWrite) pi.SetValue(o, val, null); else continue;
                    n++; PaLog("set_score: " + path + "." + target.Name + " -> " + val + " (" + (side == 1 ? "home" : "away") + ", " + why + ")");
                }
                catch (Exception ex) { PaLog("set_score: could not set " + path + "." + target.Name + ": " + ex.Message); }
            }
            return n;
        }
        bool BallXZ(out Vector2 v)
        {
            v = new Vector2();
            try { object bm = AnStatic("BallManager", "instance"); object r = bm == null ? null : XCall(bm, "GetPosition_XZ"); if (r is Vector2) { v = (Vector2)r; return true; } } catch { }
            return false;
        }
        float catchTrackLog;
        // after a short catch by the away team: roughly (throw depth + the distance the ball has travelled since the catch) is the gain; once it reaches "big", the crowd reacts right then
        // the line of scrimmage (MatchManager.ballOn) and the ball's position when it is thrown tell which of the ball's two floor coordinates runs along the field; after that the gain is a plain distance from the line
        static int catchAxKept;
        void CatchCalib()
        {
            catchAx = 0; object mm = AnStatic("MatchManager", "instance"); if (mm == null) return; Vector2 p; if (!BallXZ(out p)) return;
            float los = PfdF(XGet(mm, "ballOn")); catchLos = los; catchSign = MusFlag("OffenseGoingNorth") ? 1 : -1;
            float dx = Math.Abs(p.x - los), dy = Math.Abs(p.y - los);
            if (Math.Abs(los) >= 4f && Math.Min(dx, dy) < 9f && Math.Abs(dx - dy) > 3f) catchAx = dx < dy ? 1 : 2;
            if (catchAx != 0) catchAxKept = catchAx; else if (catchAxKept != 0) catchAx = catchAxKept;      // v1.29.92: the field does not turn between plays - a play where the ball is too close to the line to tell reuses the axis learned on an earlier one (otherwise the throw distance was used, which can be double the real catch depth)
            if (catchLogs < 40) PaLog("catch calib: ballOn " + los.ToString("F2", CultureInfo.InvariantCulture) + ", ball at (" + p.x.ToString("F1", CultureInfo.InvariantCulture) + ", " + p.y.ToString("F1", CultureInfo.InvariantCulture) + "), long axis " + (catchAx == 0 ? "unknown" : catchAx == 1 ? "x" : "y") + ", offense " + (catchSign > 0 ? "+" : "-"));
        }
        bool CatchGain(Vector2 p, out float yd)
        {
            yd = 0f; if (catchAx == 0) return false;
            float d = catchSign * ((catchAx == 1 ? p.x : p.y) - catchLos), ad = Math.Abs(d), y = ad / 0.48f;
            try { Type ft = FindTypeAny("FieldManager"); MethodInfo conv = ft == null ? null : ft.GetMethod("ConvertDistanceToYards", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); if (conv != null) y = PfdF(conv.Invoke(null, new object[] { ad })); } catch { }
            yd = d < 0f ? -y : y; return true;
        }
        void CatchTrackTick(float now, bool act)
        {
            if (!catchTrackOn) return;
            if (!act || MusFlag("IsPlayOver") || catchFiredThisPlay || sfxNativeCrowdAt >= catchStartAt) { catchTrackOn = false; return; }
            Vector2 p; if (!BallXZ(out p)) return;
            float tg;
            if (CatchGain(p, out tg))
            {
                float need0 = sfxAwayBigYards >= 0f ? sfxAwayBigYards : paBigPlay;
                if (now - catchTrackLog > 1f && catchLogs < 60) { catchTrackLog = now; PaLog("catch track: gain so far " + tg.ToString("F1", CultureInfo.InvariantCulture) + " yd (need " + need0.ToString("F0", CultureInfo.InvariantCulture) + ")"); }
                if (tg >= need0) { catchTrackOn = false; catchFiredThisPlay = true; catchPendCat = sfxAwayBig == "positive" ? "crowd_positive" : "crowd_negative"; catchPendAt = now; PaLog("catch track: the gain reached " + tg.ToString("F1", CultureInfo.InvariantCulture) + " yd - crowd now"); }
                return;
            }
            float ddx = p.x - catchTrackStart.x, ddy = p.y - catchTrackStart.y, d = (float)Math.Sqrt(ddx * ddx + ddy * ddy), yd = d / 0.48f;
            try { Type ft = FindTypeAny("FieldManager"); MethodInfo conv = ft == null ? null : ft.GetMethod("ConvertDistanceToYards", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); if (conv != null) yd = PfdF(conv.Invoke(null, new object[] { d })); } catch { }
            float need = sfxAwayBigYards >= 0f ? sfxAwayBigYards : paBigPlay;
            if (now - catchTrackLog > 1f && catchLogs < 60) { catchTrackLog = now; PaLog("catch track: moved " + yd.ToString("F1", CultureInfo.InvariantCulture) + " yd since the catch, est. gain " + (catchTrackBase + yd).ToString("F1", CultureInfo.InvariantCulture) + " (need " + need.ToString("F0", CultureInfo.InvariantCulture) + ")"); }
            if (catchTrackBase + yd >= need)
            {
                catchTrackOn = false; catchFiredThisPlay = true; catchPendCat = sfxAwayBig == "positive" ? "crowd_positive" : "crowd_negative"; catchPendAt = now;
                PaLog("catch track: big gain after the catch (est. " + (catchTrackBase + yd).ToString("F1", CultureInfo.InvariantCulture) + " yd)");
            }
        }
        void HookCatch()
        {
            Type t = FindTypeAny("BallManager"); if (t == null) { Logger.LogWarning("SCOREBUG catch: BallManager not found"); return; }
            try
            {
                MethodInfo thr = null, cat = null;
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)) { if (m.Name == "Throw" && m.GetParameters().Length == 3) thr = m; if (m.Name == "DetermineSuccessfulCatch" && m.GetParameters().Length == 1) cat = m; }
                HarmonyLib.Harmony hm = new HarmonyLib.Harmony("hazen.mymod.scorebug.catch");
                if (thr != null) hm.Patch(thr, new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("Throw_Pre", BindingFlags.NonPublic | BindingFlags.Static)));
                if (cat != null) hm.Patch(cat, null, new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("Catch_Post", BindingFlags.NonPublic | BindingFlags.Static)));
                Logger.LogInfo("SCOREBUG catch: hooked Throw " + (thr != null) + ", DetermineSuccessfulCatch " + (cat != null));
            }
            catch (Exception e) { Logger.LogWarning("SCOREBUG catch hook failed: " + e.Message); }
        }
        static void GameLogAdd_Post(string log) { EvWrite("LOG", log); }
        static void GameLogCur_Post(string __result) { if (!string.IsNullOrEmpty(__result)) { EvWrite("CUR", __result); try { RefFromPlayText(__result); } catch { } } }






        // ---------------------------------------------------------------- flag_trace (v1.17.0)
        // Diagnostic for the music feature: for 2 minutes, logs every change of the game's bool / int / enum state (static members of Game, plus
        // PlayManager / MatchManager instances) with a timestamp, so the moments "play ended" and "huddle breaks" can be told apart.
        bool ftPending; float ftEnd, ftNext; int ftLines; readonly Dictionary<string, string> ftLast = new Dictionary<string, string>();
        readonly List<KeyValuePair<string, Func<string>>> ftProbes = new List<KeyValuePair<string, Func<string>>>();
        void FlagTraceBuild()
        {
            ftProbes.Clear(); ftLast.Clear();
            BindingFlags st = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, inst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            foreach (string tn in new[] { "Game", "PlayManager", "MatchManager", "TimeManager" })
            {
                Type t = FindTypeAny(tn); if (t == null) continue;
                object instObj = null; bool isStaticClass = tn == "Game" || tn == "TimeManager";
                if (!isStaticClass) { FieldInfo fi = t.GetField("instance", st); instObj = fi == null ? null : fi.GetValue(null); if (instObj == null) continue; }
                BindingFlags fl = (isStaticClass ? st : inst) | BindingFlags.DeclaredOnly; int n = 0;
                foreach (PropertyInfo pi in t.GetProperties(fl))
                {
                    if (n > 160 || pi.GetIndexParameters().Length > 0 || pi.GetGetMethod(true) == null) continue;
                    Type pt = pi.PropertyType; if (!(pt == typeof(bool) || pt == typeof(int) || pt.IsEnum)) continue;
                    PropertyInfo pc = pi; object o = instObj; n++;
                    ftProbes.Add(new KeyValuePair<string, Func<string>>(tn + "." + pi.Name, () => { try { object v = pc.GetValue(o, null); return v == null ? "null" : v.ToString(); } catch { return "?"; } }));
                }
                foreach (FieldInfo fi in t.GetFields(fl))
                {
                    if (n > 160) break; Type ft = fi.FieldType; if (!(ft == typeof(bool) || ft == typeof(int) || ft.IsEnum)) continue;
                    if (fi.Name.IndexOf("BackingField", StringComparison.Ordinal) >= 0) continue;
                    FieldInfo fc = fi; object o = instObj; n++;
                    ftProbes.Add(new KeyValuePair<string, Func<string>>(tn + "." + fi.Name, () => { try { object v = fc.GetValue(o); return v == null ? "null" : v.ToString(); } catch { return "?"; } }));
                }
            }
            foreach (KeyValuePair<string, Func<string>> kv in ftProbes) ftLast[kv.Key] = kv.Value();
            Logger.LogInfo("SCOREBUG flag_trace: watching " + ftProbes.Count + " game states for 2 minutes (play a couple of downs; remove the flag_trace line from scorebug.txt afterwards)");
        }
        void FlagTracePoll()
        {
            float now = Time.realtimeSinceStartup;
            if (ftPending && refInMatch && ftEnd <= 0f) { ftPending = false; ftLines = 0; FlagTraceBuild(); ftEnd = now + 120f; ftNext = 0f; }
            else if (ftPending && ftEnd > 0f) ftPending = false;
            if (ftEnd <= 0f) return;
            if (now > ftEnd) { ftEnd = 0f; ftProbes.Clear(); Logger.LogInfo("SCOREBUG flag_trace: finished"); return; }
            if (now < ftNext) return; ftNext = now + 0.1f;
            foreach (KeyValuePair<string, Func<string>> kv in ftProbes)
            {
                string cur = kv.Value(), old;
                if (ftLast.TryGetValue(kv.Key, out old) && old != cur)
                {
                    ftLast[kv.Key] = cur;
                    if (ftLines++ < 1500) Logger.LogInfo("SCOREBUG trace t=" + now.ToString("F1", CultureInfo.InvariantCulture) + " " + kv.Key + ": " + old + " -> " + cur);
                }
            }
        }

        // ---------------------------------------------------------------- announcer distance diagnostic (v1.16.3)
        // AnnouncerAudio.PlayBeforePlayComment computes its own "yards to go" = ConvertDistanceToYards(FindDifference(firstDown, ballOn)).
        // This logs that number next to what the scoreboard shows, so a wrong announcement can be traced to its cause.
        static object anScore; static int anLogged;
        void HookAnnouncerDiag()
        {
            sLog = Logger;
            Type at = FindTypeAny("AnnouncerAudio"); if (at == null) { Logger.LogWarning("SCOREBUG announcer diag: AnnouncerAudio not found"); return; }
            MethodInfo m = at.GetMethod("PlayBeforePlayComment", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null);
            MethodInfo pre = typeof(ScoreBug).GetMethod("AnDiag_Pre", BindingFlags.NonPublic | BindingFlags.Static);
            if (m == null || pre == null) { Logger.LogWarning("SCOREBUG announcer diag: PlayBeforePlayComment not found"); return; }
            new HarmonyLib.Harmony("hazen.mymod.scorebug.andiag").Patch(m, new HarmonyLib.HarmonyMethod(pre), null);
            Logger.LogInfo("SCOREBUG announcer diag: hooked PlayBeforePlayComment");
            MethodInfo ym = at.GetMethod("BeforePlay_PlayYardsToGo", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[] { typeof(int) }, null);
            MethodInfo ypre = typeof(ScoreBug).GetMethod("AnYards_Pre", BindingFlags.NonPublic | BindingFlags.Static);
            if (ym != null && ypre != null) { new HarmonyLib.Harmony("hazen.mymod.scorebug.anyards").Patch(ym, new HarmonyLib.HarmonyMethod(ypre), null); Logger.LogInfo("SCOREBUG announcer diag: hooked BeforePlay_PlayYardsToGo (announcer_yards_skip)"); }
            else Logger.LogWarning("SCOREBUG announcer diag: BeforePlay_PlayYardsToGo not found");
            // which clip does the game really load for each yards-to-go number?
            Type pdt = FindTypeAny("PersistentData"); MethodInfo la = null;
            if (pdt != null) foreach (MethodInfo mm in pdt.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)) { ParameterInfo[] pp = mm.GetParameters(); if (mm.Name == "LoadAudio" && pp.Length == 2 && pp[0].ParameterType.Name == "AudioGroup") { la = mm; break; } }
            MethodInfo lpost = typeof(ScoreBug).GetMethod("AnLoad_Post", BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo lpre = typeof(ScoreBug).GetMethod("AnLoad_Pre", BindingFlags.NonPublic | BindingFlags.Static);
            if (la != null && lpost != null) { new HarmonyLib.Harmony("hazen.mymod.scorebug.anload").Patch(la, new HarmonyLib.HarmonyMethod(lpre), new HarmonyLib.HarmonyMethod(lpost)); Logger.LogInfo("SCOREBUG announcer diag: hooked PersistentData.LoadAudio"); }
            else Logger.LogWarning("SCOREBUG announcer diag: PersistentData.LoadAudio(AudioGroup,int) not found");
        }
        static object AnStatic(string type, string member)
        {
            Type t = FindTypeAny(type); if (t == null) return null;
            FieldInfo f = t.GetField(member, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); if (f != null) return f.GetValue(null);
            PropertyInfo p = t.GetProperty(member, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); return p == null ? null : p.GetValue(null, null);
        }
        static int anLoadLogged;
        static void AnLoad_Post(object __0, int __1, object __result)
        {
            try
            {
                if (anLoadLogged > 300 || sLog == null) return;
                string path = XGet(__0, "path") as string ?? ""; if (path.IndexOf("YARDS_TO_GO", StringComparison.OrdinalIgnoreCase) < 0) return;
                anLoadLogged++;
                UnityEngine.Object uo = __result as UnityEngine.Object;
                sLog.LogInfo("SCOREBUG announcer clip: asked for number " + anAsked + " -> loaded clip " + __1 + " '" + (uo == null ? "null" : uo.name) + "'" + (anAsked != __1 ? "  [remapped]" : "") + "  (group " + path + ")");
            }
            catch { }
        }
        static readonly Dictionary<int, int> anMap = new Dictionary<int, int>(); static readonly HashSet<int> anSkip = new HashSet<int>(); static int anAsked; static bool anBypass;
        static bool AnYards_Pre(int __0) { return !anSkip.Contains(__0); }      // false = the announcer says no distance at all
        static void AnLoad_Pre(object __0, ref int __1)
        {
            try
            {
                anAsked = __1; if (anBypass || anMap.Count == 0) return;
                string path = XGet(__0, "path") as string ?? ""; if (path.IndexOf("YARDS_TO_GO", StringComparison.OrdinalIgnoreCase) < 0) return;
                int m; if (anMap.TryGetValue(__1, out m) && m >= 1) __1 = m;
            }
            catch { }
        }
        // announcer_test: plays clips 1..16 of the yards-to-go group in order (unremapped), one every ~2 s, logging each clip's file name
        bool anTestPending; string anTestArg = ""; int anAuditIdx; float anAuditNext; object anAudSrc; readonly List<string> anAuditList = new List<string>(); int anAuditGrp;
        // ---------- in-game music between plays ----------
        static bool musTdOnce; static bool musDecompress = true; static int musDriftStep; static bool musLogged; static bool musErrOnce; static bool musOn = true; static bool musHomeTdOnly = true; static float musHp, musLp, musDist, musFadeDelay = 2f, musPenDecidedAt = -999f; static string musTdSong = ""; static bool musTdOnly = true, musRescan; static float musVol = 0.35f, musFadeOut = 2f, musFadeIn = 0f, musDelay = 2f, musTdDelay = 0f, musRevMix = -1f, musRevDecay = -1f, musEchoMs = -1f, musEchoMix = -1f, musEchoFb = -1f; static string musFolderCfg = "", musReverb = ""; static bool musResume = false, musFxDirty = true;
        object musSrc; Type musCbT; string musDirLoaded = ""; List<string> musFiles = new List<string>(); List<int> musOrder = new List<int>(); int musPos = -1;
        MusicStream musStream; object musClip; string musName = ""; int musState; // 0 idle, 1 delay, 2 playing, 3 fading out, 4 paused (kept for next gap), 5 delay before resuming
        float musT, musLevel; float musScanAt; bool musWarned; int musLastTrack = -1;
        static readonly Dictionary<string, MemberInfo> musFlagCache = new Dictionary<string, MemberInfo>();
        static bool MusFlag(string name)
        {
            try
            {
                MemberInfo m; if (!musFlagCache.TryGetValue(name, out m))
                {
                    Type g = FindTypeAny("Game"); if (g == null) return false;
                    BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                    m = (MemberInfo)g.GetProperty(name, bf) ?? g.GetField(name, bf); if (m == null) return false; musFlagCache[name] = m;
                }
                object v = m is PropertyInfo ? ((PropertyInfo)m).GetValue(null, null) : ((FieldInfo)m).GetValue(null);
                return v is bool && (bool)v;
            }
            catch { return false; }
        }
        // Reads a PCM WAV from memory and hands samples to Unity as they are needed (the whole song is never decoded into floats).
        class MusicStream
        {
            public byte[] Data; public int Start, Len, Channels, Rate, Bits; public bool Float; public int Pos; public int TotalFrames;
            public static MusicStream Open(string path, out string err)
            {
                err = ""; byte[] b = File.ReadAllBytes(path);
                if (b.Length < 44 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F') { err = "not a RIFF/WAV file"; return null; }
                MusicStream s = new MusicStream(); s.Data = b; int p = 12; int fmtTag = 0; bool haveFmt = false, haveData = false;
                while (p + 8 <= b.Length)
                {
                    string id = Encoding.ASCII.GetString(b, p, 4); int sz = BitConverter.ToInt32(b, p + 4); int body = p + 8;
                    if (id == "fmt ")
                    {
                        fmtTag = BitConverter.ToUInt16(b, body); s.Channels = BitConverter.ToUInt16(b, body + 2); s.Rate = BitConverter.ToInt32(b, body + 4); s.Bits = BitConverter.ToUInt16(b, body + 14);
                        if (fmtTag == 0xFFFE && sz >= 26) fmtTag = BitConverter.ToUInt16(b, body + 24);
                        haveFmt = true;
                    }
                    else if (id == "data") { s.Start = body; s.Len = (sz < 0 || body + sz > b.Length) ? b.Length - body : sz; haveData = true; break; }
                    if (sz < 0) break;
                    p = body + sz + (sz & 1);
                }
                if (!haveFmt || !haveData) { err = "missing fmt/data chunk"; return null; }
                s.Float = fmtTag == 3;
                if (!(fmtTag == 1 || fmtTag == 3)) { err = "compressed WAV (format " + fmtTag + ") - re-export as PCM"; return null; }
                if (!s.Float && s.Bits != 8 && s.Bits != 16 && s.Bits != 24 && s.Bits != 32) { err = s.Bits + "-bit not supported"; return null; }
                if (s.Float && s.Bits != 32) { err = "only 32-bit float supported"; return null; }
                if (s.Channels < 1 || s.Channels > 8 || s.Rate < 8000) { err = "odd channel count / sample rate"; return null; }
                s.TotalFrames = s.Len / (s.Channels * (s.Bits / 8)); if (s.TotalFrames < 1) { err = "empty"; return null; }
                return s;
            }
            public void Read(float[] buf)
            {
                int bps = Bits / 8, n = buf.Length, i = 0, total = Channels * TotalFrames;
                while (i < n && Pos < total)
                {
                    int off = Start + Pos * bps; float v;
                    if (Float) v = BitConverter.ToSingle(Data, off);
                    else if (Bits == 16) v = (short)(Data[off] | (Data[off + 1] << 8)) / 32768f;
                    else if (Bits == 8) v = (Data[off] - 128) / 128f;
                    else if (Bits == 24) v = ((Data[off] << 8 | Data[off + 1] << 16 | Data[off + 2] << 24) >> 8) / 8388608f;
                    else v = BitConverter.ToInt32(Data, off) / 2147483648f;
                    buf[i++] = v; Pos++;
                }
                while (i < n) buf[i++] = 0f;
            }
        }
        string MusDir()
        {
            string f = musFolderCfg.Length > 0 ? musFolderCfg : "InGameMusic";
            return Path.IsPathRooted(f) ? f : Path.Combine(Path.Combine(Paths.GameRootPath, "Mods"), f);
        }
        int MusScore(string name) { int v; return int.TryParse((TextOf(GetC(name)) ?? "").Trim(), out v) ? v : -1; }
        void MusLog(string m) { Logger.LogInfo("SCOREBUG music: t=" + Time.realtimeSinceStartup.ToString("F1", CultureInfo.InvariantCulture) + " " + m); }
        string musLastPath = "", musTdPath = "", musTdLogged = "";
        // looks at the folder (every ~10 s while a match runs); new songs join the shuffle, deleted ones leave it, nothing restarts
        void MusScan()
        {
            string d = MusDir(); bool sameDir = d == musDirLoaded; musDirLoaded = d;
            try { if (!Directory.Exists(d)) Directory.CreateDirectory(d); } catch { }
            List<string> nl = new List<string>();
            try
            {
                string[] all = Directory.GetFiles(d); HashSet<string> wavBases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string f in all) if (f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) wavBases.Add(Path.GetFileNameWithoutExtension(f));
                foreach (string f in all)
                {
                    string fn = Path.GetFileName(f); if (fn.StartsWith(".")) continue;
                    bool w = f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase), o = f.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase);
                    if (w || (o && !wavBases.Contains(Path.GetFileNameWithoutExtension(f)))) nl.Add(f);
                }
                nl.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch { }
            string tdp = "";
            if (musTdSong.Length > 0)
            {
                string want = musTdSong.Trim();
                foreach (string f in nl) { string fn = Path.GetFileName(f), bn = Path.GetFileNameWithoutExtension(f); if (fn.Equals(want, StringComparison.OrdinalIgnoreCase) || bn.Equals(want, StringComparison.OrdinalIgnoreCase)) { tdp = f; break; } }
                if (tdp.Length == 0) foreach (string f in nl) if (Path.GetFileName(f).IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) { tdp = f; break; }
            }
            if (tdp != musTdPath || (musTdSong != musTdLogged)) { musTdPath = tdp; musTdLogged = musTdSong; if (musTdSong.Length > 0) MusLog("touchdown song " + (tdp.Length > 0 ? "= '" + Path.GetFileName(tdp) + "'" + (musTdOnly ? " (kept out of the normal shuffle)" : "") : "'" + musTdSong + "' NOT FOUND in the folder")); }
            if (musTdOnly && tdp.Length > 0) nl.Remove(tdp);
            if (sameDir && musLogged && nl.Count == musFiles.Count) { bool same = true; for (int i = 0; i < nl.Count; i++) if (nl[i] != musFiles[i]) { same = false; break; } if (same) return; }
            // keep the part of the shuffle that hasn't played yet, drop songs that are gone, slot new ones in at random
            List<string> rest = new List<string>();
            if (sameDir && musPos >= 0) for (int k = musPos; k < musOrder.Count; k++) { string pth = musFiles[musOrder[k]]; if (nl.Contains(pth)) rest.Add(pth); }
            int added = 0; System.Random rnd = new System.Random();
            if (sameDir && musPos >= 0) foreach (string pth in nl) if (!musFiles.Contains(pth)) { rest.Insert(rnd.Next(rest.Count + 1), pth); added++; }
            bool keep = sameDir && musPos >= 0;
            musFiles = nl; musOrder.Clear();
            if (keep) { foreach (string pth in rest) musOrder.Add(musFiles.IndexOf(pth)); musPos = 0; } else musPos = -1;
            musLogged = true;
            MusLog("" + musFiles.Count + " song file(s) (wav/mp3/ogg) in " + d + (added > 0 ? " (" + added + " new)" : "") + (musFiles.Count == 0 ? " (drop .wav/.mp3/.ogg files there; no restart needed)" : ""));
        }
        int MusNextIndex()
        {
            if (musFiles.Count == 0) return -1;
            if (musPos < 0 || musPos >= musOrder.Count)
            {
                musOrder.Clear(); for (int i = 0; i < musFiles.Count; i++) musOrder.Add(i);
                System.Random r = new System.Random();
                for (int i = musOrder.Count - 1; i > 0; i--) { int j = r.Next(i + 1); int t = musOrder[i]; musOrder[i] = musOrder[j]; musOrder[j] = t; }
                if (musOrder.Count > 1 && musFiles[musOrder[0]] == musLastPath) { int t = musOrder[0]; musOrder[0] = musOrder[1]; musOrder[1] = t; }
                musPos = 0;
            }
            return musOrder[musPos++];
        }
        void MusSetVol(float v)
        {
            musLevel = v; if (!MusSrcAlive()) return;
            PropertyInfo vp = refTAS.GetProperty("volume"); if (vp != null) vp.SetValue(musSrc, Mathf.Clamp01(v * v * musVol), null);   // squared: sounds like an even fade
        }
        bool MusSrcAlive() { UnityEngine.Object o = musSrc as UnityEngine.Object; return musSrc != null && o != null; }
        void MusCall(string name) { MethodInfo m = refTAS.GetMethod(name, Type.EmptyTypes); if (m != null) m.Invoke(musSrc, null); }
        object musReq; string musReqPath = ""; float musPlayAt; int musFails;
        int MusStartTrack(string forced = null)  // 0 = nothing playable, 1 = playing, 2 = loading (mp3/ogg)
        {
            if (refTAS == null) refTAS = FindType("UnityEngine.AudioSource");
            if (refTAC == null) refTAC = FindType("UnityEngine.AudioClip");
            for (int attempt = 0; attempt < Math.Max(1, musFiles.Count); attempt++)
            {
                string path, err = "";
                if (forced != null && attempt == 0) path = forced; else { int idx = MusNextIndex(); if (idx < 0) return 0; path = musFiles[idx]; } MusicStream st = null;
                bool isWav = path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);
                if (MusSrcAlive())      // every song gets a brand-new audio source, like the first one of the game (a reused source made later songs come in part-way)
                {
                    try { MusDropClip(); GameObject og = ((Component)musSrc).gameObject; musSrc = null; UnityEngine.Object.Destroy(og); } catch { musSrc = null; }
                }
                if (!MusSrcAlive())
                {
                    GameObject go = new GameObject("SB_Music"); UnityEngine.Object.DontDestroyOnLoad(go); musSrc = go.AddComponent(refTAS);
                    PropertyInfo sb = refTAS.GetProperty("spatialBlend"); if (sb != null) sb.SetValue(musSrc, 0f, null);
                    PropertyInfo lp = refTAS.GetProperty("loop"); if (lp != null) lp.SetValue(musSrc, false, null);
                    musFxDirty = true;
                }
                if (!isWav)
                {
                    try
                    {
                        Type umm = FindTypeAny("UnityEngine.Networking.UnityWebRequestMultimedia"), at = FindTypeAny("UnityEngine.AudioType");
                        if (umm == null || at == null) { if (!musWarned) { musWarned = true; Logger.LogWarning("SCOREBUG music: this game build can't decode mp3/ogg (no UnityWebRequestAudio module) - convert them to .wav"); } continue; }
                        bool ogg = path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase);
                        object atv = Enum.Parse(at, ogg ? "OGGVORBIS" : "MPEG");
                        MethodInfo gac = null; foreach (MethodInfo m in umm.GetMethods(BindingFlags.Public | BindingFlags.Static)) { ParameterInfo[] ps = m.GetParameters(); if (m.Name == "GetAudioClip" && ps.Length == 2 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == at) { gac = m; break; } }
                        if (gac == null) { if (!musWarned) { musWarned = true; Logger.LogWarning("SCOREBUG music: UnityWebRequestMultimedia.GetAudioClip not found"); } continue; }
                        object req = gac.Invoke(null, new object[] { new Uri(path).AbsoluteUri, atv });
                        object dh = XGet(req, "downloadHandler");
                        PropertyInfo sa = dh.GetType().GetProperty("streamAudio"); if (sa != null) sa.SetValue(dh, false, null);
                        PropertyInfo cp = dh.GetType().GetProperty("compressed"); if (cp != null) cp.SetValue(dh, !musDecompress, null);
                        req.GetType().GetMethod("SendWebRequest", Type.EmptyTypes).Invoke(req, null);
                        MusDropClip(); musReq = req; musReqPath = path; musName = Path.GetFileName(path); musLastPath = path;
                        return 2;
                    }
                    catch (Exception e) { Logger.LogWarning("SCOREBUG music: skipping '" + Path.GetFileName(path) + "': " + e.Message); continue; }
                }
                try { st = MusicStream.Open(path, out err); } catch (Exception e) { err = e.Message; }
                if (st == null) { Logger.LogWarning("SCOREBUG music: skipping '" + Path.GetFileName(path) + "': " + err); continue; }
                if (musCbT == null) musCbT = refTAC.GetNestedType("PCMReaderCallback");
                MethodInfo create = null; foreach (MethodInfo m in refTAC.GetMethods(BindingFlags.Public | BindingFlags.Static)) { ParameterInfo[] ps = m.GetParameters(); if (m.Name == "Create" && ps.Length == 6 && ps[5].ParameterType == musCbT) { create = m; break; } }
                if (create == null) { if (!musWarned) { musWarned = true; Logger.LogWarning("SCOREBUG music: this Unity build has no streaming AudioClip.Create"); } return 0; }
                Delegate cb = Delegate.CreateDelegate(musCbT, st, typeof(MusicStream).GetMethod("Read"));
                object clip = create.Invoke(null, new object[] { "SB_MusicClip", st.TotalFrames, st.Channels, st.Rate, true, cb });
                MusDropClip(); musName = Path.GetFileName(path); musLastPath = path; musStream = st;
                MusAttach(clip, true);
                MusLog("now playing '" + musName + "' (" + (st.TotalFrames / (float)st.Rate).ToString("F0", CultureInfo.InvariantCulture) + " s)");
                return 1;
            }
            return 0;
        }
        void MusAttach(object clip, bool play)
        {
            musClip = clip; refTAS.GetProperty("clip").SetValue(musSrc, clip, null); MusSetVol(musFadeIn <= 0f ? 1f : 0f); try { PropertyInfo tp0 = refTAS.GetProperty("time"); if (tp0 != null) tp0.SetValue(musSrc, 0f, null); } catch { } MusCall("Play"); musPlayAt = Time.realtimeSinceStartup; musPosLogged = false; musDriftStep = 0;
            if (!play) MusCall("Pause");
        }
        void MusDropClip()
        {
            try
            {
                if (MusSrcAlive()) { MusCall("Stop"); refTAS.GetProperty("clip").SetValue(musSrc, null, null); }
                UnityEngine.Object o = musClip as UnityEngine.Object; if (o != null) UnityEngine.Object.Destroy(o);
                if (musReq != null) { IDisposable d = musReq as IDisposable; if (d != null) d.Dispose(); }
            }
            catch { }
            musClip = null; musStream = null; musReq = null;
        }
        void MusAfterStart(int r, float now)
        {
            if (r == 1) { musState = 2; musPlayAt = now; musFails = 0; }
            else if (r == 2) musState = 6;
            else { musState = 0; musT = now + 10f; }
        }
        // reverb + echo on the music: every value follows the referee's setting unless a music_* line overrides it
        void MusApplyFx()
        {
            if (!MusSrcAlive()) return; musFxDirty = false;
            GameObject go = ((Component)musSrc).gameObject;
            string rvName = musReverb.Length > 0 ? musReverb : refReverb;
            float rvMix = musRevMix >= 0f ? musRevMix : refRevMix, rvDecay = musRevDecay >= 0f ? musRevDecay : refRevDecayMs;
            float ecMs = musEchoMs >= 0f ? musEchoMs : refEchoMs, ecMix = musEchoMix >= 0f ? musEchoMix : refEchoMix, ecFb = musEchoFb >= 0f ? musEchoFb : refEchoFb;
            ApplyFxChain(go, musHp, musLp, musDist, rvName, rvMix, rvDecay, ecMs, ecMix, ecFb);
        }
        static void ApplyFxChain(GameObject go, float hp, float lp, float dist, string rvName, float rvMix, float rvDecay, float ecMs, float ecMix, float ecFb)
        {
            FxSet(go, "UnityEngine.AudioHighPassFilter", hp > 0f, "cutoffFrequency", hp);
            FxSet(go, "UnityEngine.AudioLowPassFilter", lp > 0f, "cutoffFrequency", lp);
            FxSet(go, "UnityEngine.AudioDistortionFilter", dist > 0f, "distortionLevel", dist);
            Component echo = FxSet(go, "UnityEngine.AudioEchoFilter", ecMix > 0f, "delay", ecMs);
            if (echo != null) { FxProp(echo, "decayRatio", Math.Max(0f, Math.Min(100f, ecFb)) / 100f); FxProp(echo, "wetMix", ecMix); FxProp(echo, "dryMix", 1f); }
            bool rv = rvName.Length > 0 && rvName.ToLowerInvariant() != "off";
            Component rc = FxSet(go, "UnityEngine.AudioReverbFilter", rv, null, 0f);
            if (rc == null || !rv) return;
            FxProp(rc, "reverbPreset", "Off"); FxProp(rc, "reverbPreset", rvName);
            if (rvDecay <= 0f && Math.Abs(rvMix - 1f) < 0.001f) return;
            string[] names = { "dryLevel", "room", "roomHF", "roomLF", "decayTime", "decayHFRatio", "reflectionsLevel", "reflectionsDelay", "reverbLevel", "reverbDelay", "hfReference", "lfReference", "diffusion", "density" };
            Dictionary<string, float> vals = new Dictionary<string, float>();
            foreach (string n in names) { float v; if (FxGet(rc, n, out v)) vals[n] = v; }
            FxProp(rc, "reverbPreset", "User");
            foreach (KeyValuePair<string, float> kv in vals) FxProp(rc, kv.Key, kv.Value);
            if (rvDecay > 0f) FxProp(rc, "decayTime", Math.Max(0.1f, Math.Min(20f, rvDecay / 1000f)));
            if (Math.Abs(rvMix - 1f) > 0.001f)
            {
                float mb = 2000f * (float)Math.Log10(Math.Max(rvMix, 0.0001f));
                FxAdd(rc, "reverbLevel", mb, -10000f, 2000f); FxAdd(rc, "reflectionsLevel", mb, -10000f, 1000f);
            }
        }
        float musTestUntil; bool musPosLogged;
        void MusTestSong(float now)
        {
            if (musTdPath.Length == 0) { MusLog("test: no touchdown song - set music_touchdown_song and put the file in the music folder"); return; }
            MusDropClip(); musGapTd = false; musTestUntil = now + 20f;
            MusAfterStart(MusStartTrack(musTdPath), now);
            MusLog("test: playing the touchdown song");
        }
        float musGapStart, musSnapAt, musPenFalseAt, musFadeAt; bool musGapTd, musPrevAct, musHoldLogged, musSilent; int musHomeSnap = -1, musAwaySnap = -1; MethodInfo musPenM; Type musPenT;
        bool MusRefBusy(float now) { return refCur != null || refCalls.Count > 0 || now < refNext + 0.5f; }
        bool MusPenOnPlay()
        {
            try
            {
                object pm = PfdPenMgr(); if (pm == null) return false;
                if (musPenM == null || musPenT != pm.GetType()) { musPenT = pm.GetType(); musPenM = musPenT.GetMethod("IsPenaltyOnPlay", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null); }
                if (musPenM == null) return false;
                object v = musPenM.Invoke(pm, null); return v is bool && (bool)v;
            }
            catch { return false; }
        }
        static bool musRestartPending; static string musRestartSeen = null;
        void MusicPoll()
        {
            float now = Time.realtimeSinceStartup, dt = Time.unscaledDeltaTime;
            if (!musOn || !refInMatch) { if (musState != 0) { MusDropClip(); musState = 0; } return; }
            if (musDirLoaded != MusDir()) { if (musState != 0) { MusDropClip(); musState = 0; } MusScan(); musScanAt = now + 10f; }
            else if (now > musScanAt) { MusScan(); musScanAt = now + 10f; }
            if (musRescan) { musRescan = false; musScanAt = 0f; }
            if (musFiles.Count == 0 && musTdPath.Length == 0) return;
            if (musFxDirty) MusApplyFx();
            if (musRestartPending)
            {
                musRestartPending = false;
                if (musLastPath.Length > 0 && musFiles.Count > 0) { MusLog("restart requested - starting '" + Path.GetFileName(musLastPath) + "' again from the beginning on a fresh audio source"); try { MusDropClip(); } catch { } MusAfterStart(MusStartTrack(musLastPath), now); }
                else MusLog("restart requested, but nothing has played yet");
            }
            // "between plays" = the play is over and no new play is active; the huddle breaks as soon as a play is chosen (IsPlayOver goes false)
            bool act = MusFlag("IsPlayActive");
            bool gap = MusFlag("IsPlayOver") && !act;
            if (act && !musPrevAct) { musSnapAt = now; musHomeSnap = MusScore("homeScore_Txt"); musAwaySnap = MusScore("awayScore_Txt"); } musPrevAct = act;
            if (!gap) musSilent = false;
            bool pOn = MusPenOnPlay(); if (!pOn) musPenFalseAt = now;
            switch (musState)
            {
                case 0: case 4:
                    if (gap && !musSilent && now >= musT)
                    {
                        musGapTd = MusFlag("PET_IsTouchdown"); float dly = (musGapTd && musTdPath.Length > 0) ? musTdDelay : musDelay; musT = now + dly; musState = musState == 4 ? 5 : 1; musGapStart = now; musHoldLogged = false; musTdOnce = false;
                        MusLog("play over, music starts in " + dly.ToString("F1", CultureInfo.InvariantCulture) + " s (touchdown=" + musGapTd + " penaltyOnPlay=" + pOn + " refereeBusy=" + MusRefBusy(now) + ")");
                    }
                    break;
                case 1: case 5:
                    if (!gap) { musState = musState == 5 ? 4 : 0; break; }
                    if (now < musT) break;
                    if (musGapTd && musHomeTdOnly && musHomeSnap >= 0 && musAwaySnap >= 0)
                    {
                        int hh = MusScore("homeScore_Txt"), aa = MusScore("awayScore_Txt");
                        bool flagsKnow = sfxTdDecidedAt >= musGapStart;   // the sound-effects code already worked out who scored from the play flags
                        if (hh <= musHomeSnap && aa <= musAwaySnap && now - musGapStart < 8f && !flagsKnow) { if (!musHoldLogged) { musHoldLogged = true; MusLog("touchdown - waiting for the score to update"); } break; }
                        if (aa > musAwaySnap && hh <= musHomeSnap) { MusLog("away team touchdown - no music this time"); musSilent = true; musState = musState == 5 ? 4 : 0; break; }
                        if (hh <= musHomeSnap && aa <= musAwaySnap && flagsKnow && !sfxTdHomeLast) { MusLog("away team touchdown (scoreboard not updated, taken from the play flags) - no music this time"); musSilent = true; musState = musState == 5 ? 4 : 0; break; }
                        bool firstTd = !musTdOnce;   // (this runs every frame while the referee is busy: log it once per touchdown, not 30 times a second)
                        if (hh <= musHomeSnap && firstTd) MusLog(flagsKnow ? "touchdown by the home team (scoreboard not updated, taken from the play flags)" : "touchdown but the score never changed - treating it as the home team's");
                        if (firstTd) { musTdOnce = true; musHoldLogged = false; }
                    }
                    if (now - musGapStart < 40f && (MusRefBusy(now) || ((pOn && musPenFalseAt >= musSnapAt && musPenDecidedAt < musGapStart) || refPopSlug.Length > 0)))
                    { if (!musHoldLogged) { musHoldLogged = true; MusLog("waiting for the referee / penalty decision"); } break; }
                    if (musState == 1 || !musResume || !MusSrcAlive() || musClip == null)
                    {
                        string forced = (musGapTd && musTdPath.Length > 0) ? musTdPath : null;
                        if (forced != null) MusLog("touchdown! playing '" + Path.GetFileName(forced) + "'");
                        MusAfterStart(MusStartTrack(forced), now);
                    }
                    else { MusCall("UnPause"); musState = 2; musPlayAt = now; }
                    break;
                case 2:
                    if (!MusSrcAlive()) { musState = 0; break; }
                    if (!gap && now >= musTestUntil) { musState = 3; musFadeAt = now + musFadeDelay; MusLog("play chosen - fading out in " + musFadeDelay.ToString("F1", CultureInfo.InvariantCulture) + " s"); break; }
                    if (!musPosLogged && now >= musPlayAt + 0.6f)
                    {
                        musPosLogged = true;
                        try
                        {
                            float tm = Convert.ToSingle(refTAS.GetProperty("time").GetValue(musSrc, null)); float ln = musClip == null ? 0f : Convert.ToSingle(XGet(musClip, "length"));
                            object lsd = musClip == null ? null : XGet(musClip, "loadState");
                            try
                            {
                                if (musClip != null)
                                {
                                    int ch = Convert.ToInt32(XGet(musClip, "channels")), fq = Convert.ToInt32(XGet(musClip, "frequency")), sm = Convert.ToInt32(XGet(musClip, "samples"));
                                    MethodInfo gd = refTAC.GetMethod("GetData", new[] { typeof(float[]), typeof(int) });
                                    if (musClipLog && gd != null && sm > fq * 4)
                                    {
                                        float[] w = new float[fq * ch]; double r0 = 0, r1 = 0, r2 = 0; int at = Math.Min(sm - fq - 1, (int)(tm * fq));
                                        gd.Invoke(musClip, new object[] { w, 0 }); foreach (float f in w) r0 += f * f; r0 = Math.Sqrt(r0 / w.Length);
                                        gd.Invoke(musClip, new object[] { w, at }); foreach (float f in w) r1 += f * f; r1 = Math.Sqrt(r1 / w.Length);
                                        gd.Invoke(musClip, new object[] { w, Math.Min(sm - fq - 1, 50 * fq) }); foreach (float f in w) r2 += f * f; r2 = Math.Sqrt(r2 / w.Length);
                                        MusLog("clip data: " + sm + " samples, " + fq + " Hz, " + ch + " ch; level at 0 s " + r0.ToString("F3", CultureInfo.InvariantCulture) + ", at the play position " + r1.ToString("F3", CultureInfo.InvariantCulture) + ", at 50 s " + r2.ToString("F3", CultureInfo.InvariantCulture));
                                    }
                                }
                            }
                            catch (Exception ex) { MusLog("clip data check failed: " + ex.Message); }
                            MusLog("position check: " + tm.ToString("F2", CultureInfo.InvariantCulture) + " s into '" + musName + "' (" + ln.ToString("F0", CultureInfo.InvariantCulture) + " s long, " + (now - musPlayAt).ToString("F2", CultureInfo.InvariantCulture) + " s after start, load=" + lsd + ")");
                        }
                        catch { }
                    }
                    if (musDriftStep < 4 && now >= musPlayAt + (musDriftStep == 0 ? 1.5f : musDriftStep == 1 ? 3f : musDriftStep == 2 ? 6f : 12f))
                    {
                        musDriftStep++;
                        try
                        {
                            float tm2 = Convert.ToSingle(refTAS.GetProperty("time").GetValue(musSrc, null)), exp = now - musPlayAt; float drift = tm2 - exp;
                            MusLog("drift check " + musDriftStep + ": " + tm2.ToString("F2", CultureInfo.InvariantCulture) + " s into '" + musName + "', expected about " + exp.ToString("F2", CultureInfo.InvariantCulture) + " s (drift " + drift.ToString("F2", CultureInfo.InvariantCulture) + ")" + (drift > 1.2f ? " - jumped ahead, putting it back" : ""));
                            if (drift > 1.2f) refTAS.GetProperty("time").SetValue(musSrc, Math.Max(0f, exp), null);
                        }
                        catch { }
                    }
                    MusSetVol(musFadeIn <= 0f ? 1f : Mathf.Min(1f, musLevel + dt / musFadeIn));
                    object ip = refTAS.GetProperty("isPlaying").GetValue(musSrc, null);
                    if (ip is bool && !(bool)ip && now > musPlayAt + 1f) { MusLog("track finished"); MusDropClip(); MusAfterStart(MusStartTrack(), now); }
                    break;
                case 3:
                    if (!MusSrcAlive()) { musState = 0; break; }
                    if (now < musFadeAt && !act) break;   // hold at full level for the fade delay (cut short if the ball is snapped)
                    { float dur = act ? Math.Min(0.4f, musFadeOut) : musFadeOut; MusSetVol(dur <= 0f ? 0f : Mathf.Max(0f, musLevel - dt / dur)); }
                    if (musLevel <= 0.001f) { if (musResume) { MusCall("Pause"); musState = 4; } else { MusDropClip(); musState = 0; } }
                    break;
                case 6: // mp3/ogg is being decoded by Unity
                    if (musReq == null || !MusSrcAlive()) { musState = 0; break; }
                    if (!(XGet(musReq, "isDone") is bool) || !(bool)XGet(musReq, "isDone")) break;
                    {
                        string res = Convert.ToString(XGet(musReq, "result")); object clip = null;
                        if (res == "Success") { try { object dh = XGet(musReq, "downloadHandler"); clip = XGet(dh, "audioClip"); } catch { } }
                        if (clip == null || ((UnityEngine.Object)clip) == null)
                        {
                            Logger.LogWarning("SCOREBUG music: couldn't load '" + musName + "': " + res + " " + Convert.ToString(XGet(musReq, "error")));
                            MusDropClip(); musFails++;
                            if (musFails >= Math.Max(1, musFiles.Count)) { musFails = 0; musState = 0; musT = now + 30f; }
                            else MusAfterStart(MusStartTrack(), now);
                            break;
                        }
                        IDisposable d = musReq as IDisposable; musReq = null; if (d != null) d.Dispose();
                        musFails = 0;
                        if (gap) { MusAttach(clip, true); musState = 2; MusLog("now playing '" + musName + "'"); }
                        else { MusAttach(clip, false); musState = 4; }
                    }
                    break;
            }
        }
        // ================================================================ SOUND EFFECTS ================================================================
        // Mods/SoundFX/<category>/  (or loose files starting with the category name): whistle, touchdown, third_down. wav / mp3 / ogg, a random one each time.
        static bool sfxOn = true, sfxWhistle = true, sfxTd = true, sfxBell = true, sfxHomeTdOnly = true, sfxWhistleTd = true, sfxCrowd = true, sfxCrowdPlays = true, sfxCrowdInc = true; static float sfxCrowdDelay = 0f;
        static float sfxVol = 0.5f, sfxHp, sfxLp, sfxDist, sfxRevMix = -1f, sfxRevDecay = -1f, sfxEchoMs = -1f, sfxEchoMix = -1f, sfxEchoFb = -1f, sfxWhistleDelay = 0.3f, sfxTdDelay = 0.5f, sfxBellDelay = 0.3f;
        static string sfxFolderCfg = "", sfxReverb = "", sfxTestPending = ""; static float sfxBellFade = 0.8f; static readonly Dictionary<string, string> sfxFileCfg = new Dictionary<string, string>(); static readonly Dictionary<string, float> sfxPitchCfg = new Dictionary<string, float>();
        class SfxLive { public GameObject go; public object src; public float endAt, stopAt = -1f, fadeFrom; public string cat; }
        readonly List<SfxLive> sfxLive = new List<SfxLive>();
        readonly Dictionary<string, object> sfxClips = new Dictionary<string, object>(); readonly Dictionary<string, float> sfxClipUse = new Dictionary<string, float>(); readonly Dictionary<string, string> sfxLast = new Dictionary<string, string>();
        object sfxReq; string sfxReqPath = "", sfxReqCat = ""; float sfxReqAt; bool sfxErrOnce, sfxPrevAct, sfxPrevGap; readonly HashSet<string> sfxWarnedCats = new HashSet<string>();
        float sfxEndAt, sfxTdAt, sfxBellAt, sfxGapAt; bool sfxWhistlePend, sfxTdPend, sfxBellPend; int sfxHomeSnap = -1, sfxAwaySnap = -1;

        string SfxDir() { string f = sfxFolderCfg.Length > 0 ? sfxFolderCfg : "SoundFX"; return Path.IsPathRooted(f) ? f : Path.Combine(Path.Combine(Paths.GameRootPath, "Mods"), f); }
        void SfxLog(string m) { Logger.LogInfo("SCOREBUG sfx: t=" + Time.realtimeSinceStartup.ToString("F1", CultureInfo.InvariantCulture) + " " + m); }
        static bool SfxAudio(string f) { string e = Path.GetExtension(f).ToLowerInvariant(); return e == ".wav" || e == ".mp3" || e == ".ogg"; }

        List<string> SfxFiles(string cat)
        {
            List<string> l = new List<string>(); string d = SfxDir();
            try
            {
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                string sub = Path.Combine(d, cat); if (!Directory.Exists(sub)) Directory.CreateDirectory(sub);
                foreach (string f in Directory.GetFiles(sub)) if (!Path.GetFileName(f).StartsWith(".") && SfxAudio(f)) l.Add(f);
                foreach (string f in Directory.GetFiles(d)) { string fn = Path.GetFileName(f); if (!fn.StartsWith(".") && fn.StartsWith(cat, StringComparison.OrdinalIgnoreCase) && SfxAudio(f)) l.Add(f); }
                HashSet<string> wavs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string f in l) if (f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) wavs.Add(Path.Combine(Path.GetDirectoryName(f), Path.GetFileNameWithoutExtension(f)));
                l.RemoveAll(delegate (string f) { return !f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && wavs.Contains(Path.Combine(Path.GetDirectoryName(f), Path.GetFileNameWithoutExtension(f))); });
            }
            catch { }
            return l;
        }

        // the file the next sound of a category will use: a fixed one (sfx_<category>_file) or a random one that is not the last one played
        string SfxPick(string cat)
        {
            List<string> l = SfxFiles(cat); if (l.Count == 0) return null;
            string last; sfxLast.TryGetValue(cat, out last);
            string pick = null, want; sfxFileCfg.TryGetValue(cat, out want);
            if (!string.IsNullOrEmpty(want))
            {
                foreach (string f in l) { string fn = Path.GetFileName(f), bn = Path.GetFileNameWithoutExtension(f); if (fn.Equals(want, StringComparison.OrdinalIgnoreCase) || bn.Equals(want, StringComparison.OrdinalIgnoreCase)) { pick = f; break; } }
                if (pick == null) foreach (string f in l) if (Path.GetFileName(f).IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) { pick = f; break; }
                if (pick == null && sfxWarnedCats.Add(cat + "#file")) SfxLog("sfx_" + cat + "_file '" + want + "' not found - picking at random");
            }
            if (pick == null) { pick = l[new System.Random().Next(l.Count)]; if (l.Count > 1 && pick == last) pick = l[(l.IndexOf(pick) + 1) % l.Count]; }
            sfxLast[cat] = pick; return pick;
        }

        // wav files are decoded on a background thread (a long 24-bit file takes long enough to stutter the game); the clip is made on the main thread
        class SfxDec { public string path; public float[] data; public int ch, hz; public volatile bool done; }
        class SfxPend { public string cat, path; public float at; }
        readonly Dictionary<string, SfxDec> sfxDecs = new Dictionary<string, SfxDec>(); readonly List<SfxPend> sfxPend = new List<SfxPend>(); readonly Dictionary<string, string> sfxNext = new Dictionary<string, string>();
        static readonly string[] sfxCats = { "whistle", "touchdown", "third_down", "crowd_negative", "crowd_positive", "crowd_cheer", "micd_td", "micd_big", "micd_sack", "micd_turnover", "micd_first", "micd_bad" };
        float sfxPrepAt;

        void SfxEnsure(string path)
        {
            object c; if (sfxClips.TryGetValue(path, out c) && (c as UnityEngine.Object) != null) return;
            if (sfxDecs.ContainsKey(path) || !path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) return;
            SfxDec d = new SfxDec { path = path }; sfxDecs[path] = d;
            System.Threading.Thread th = new System.Threading.Thread(delegate () { try { int ch, hz; d.data = RefReadWav(path, out ch, out hz); d.ch = ch; d.hz = hz; } catch { } d.done = true; });
            th.IsBackground = true; th.Start();
        }

        // keeps the next sound of every category decoded and ready
        void SfxPrep(float now)
        {
            if (now < sfxPrepAt) return; sfxPrepAt = now + 1f;
            foreach (string cat in sfxCats)
            {
                string cur; bool have = sfxNext.TryGetValue(cat, out cur);
                string want; sfxFileCfg.TryGetValue(cat, out want);
                if (have && (!File.Exists(cur) || (!string.IsNullOrEmpty(want) && Path.GetFileName(cur).IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0))) have = false;
                if (!have) { cur = SfxPick(cat); if (cur == null) { sfxNext.Remove(cat); continue; } sfxNext[cat] = cur; }
                SfxEnsure(cur);
            }
        }

        void SfxDecPoll(float now)
        {
            for (int i = sfxPend.Count - 1; i >= 0; i--) if (now - sfxPend[i].at > 4f) sfxPend.RemoveAt(i);
            string doneKey = null; foreach (KeyValuePair<string, SfxDec> kv in sfxDecs) if (kv.Value.done) { doneKey = kv.Key; break; }
            if (doneKey == null) return;
            SfxDec d = sfxDecs[doneKey]; sfxDecs.Remove(doneKey);
            if (d.data == null || d.ch <= 0) { SfxLog("cannot read '" + Path.GetFileName(d.path) + "'"); sfxPend.RemoveAll(delegate (SfxPend x) { return x.path == d.path; }); return; }
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            MethodInfo cr = refTAC.GetMethod("Create", new Type[] { typeof(string), typeof(int), typeof(int), typeof(int), typeof(bool) });
            object clip = cr.Invoke(null, new object[] { "sfx_" + Path.GetFileName(d.path), d.data.Length / d.ch, d.ch, d.hz, false });
            refTAC.GetMethod("SetData", new Type[] { typeof(float[]), typeof(int) }).Invoke(clip, new object[] { d.data, 0 });
            SfxCache(d.path, clip);
            if (sw.ElapsedMilliseconds > 15) SfxLog("perf: making the clip '" + Path.GetFileName(d.path) + "' took " + sw.ElapsedMilliseconds + " ms");
            for (int i = sfxPend.Count - 1; i >= 0; i--) if (sfxPend[i].path == d.path) { SfxPend pd = sfxPend[i]; sfxPend.RemoveAt(i); SfxStart(clip, pd.cat, pd.path); }
        }


        // ---- mic'd-up player sound bites after a play (micd 1): Mods/SoundFX/micd_td, micd_big, micd_sack, micd_turnover, micd_first, micd_bad  (a random file from the folder, or loose files named micd_td_*.wav)
        static bool micdOn = false, micdFx = false; static float micdChance = 0.6f, micdVol = 0.6f, micdDelay = 0.7f, micdGap = 10f; float micdAt = -1f, micdLast = -99f; string micdCat = "";
        void MicdFromEvent(PaEv e)
        {
            if (!micdOn || !sfxOn || e == null) return;
            string cat = "";
            switch (e.kind)
            {
                case "td": if (e.good) cat = "micd_td"; break;
                case "sack": cat = e.good ? "micd_sack" : "micd_bad"; break;
                case "int": case "fumble": cat = e.good ? "micd_turnover" : "micd_bad"; break;
                case "rush": case "pass": if (e.good && e.yards != int.MinValue && e.yards >= paBigPlay) cat = "micd_big"; else if (e.good && e.first) cat = "micd_first"; break;
            }
            if (cat.Length == 0) return;
            float now = Time.realtimeSinceStartup; if (cat != "micd_td" && now - micdLast < micdGap) { SfxLog("mic'd up: " + cat + " skipped (too soon after the last one)"); return; }
            if (cat != "micd_td" && new System.Random().NextDouble() > micdChance) { SfxLog("mic'd up: " + cat + " skipped (chance)"); return; }
            micdCat = cat; micdAt = now + micdDelay;
        }
        void MicdTick() { if (micdAt < 0f || Time.realtimeSinceStartup < micdAt) return; micdAt = -1f; string c = micdCat; micdCat = ""; micdLast = Time.realtimeSinceStartup; SfxPlay(c); }
        // plays the category's next sound
        void SfxPlay(string cat)
        {
            if (refTAS == null) refTAS = FindType("UnityEngine.AudioSource");
            if (refTAC == null) refTAC = FindType("UnityEngine.AudioClip");
            string pick; if (!sfxNext.TryGetValue(cat, out pick) || pick == null || !File.Exists(pick)) pick = SfxPick(cat);
            if (pick == null) { if (sfxWarnedCats.Add(cat)) SfxLog("no sound files for '" + cat + "' in " + Path.Combine(SfxDir(), cat)); return; }
            sfxNext.Remove(cat);   // the next one is chosen (and decoded) in the background
            object clip; if (sfxClips.TryGetValue(pick, out clip) && (clip as UnityEngine.Object) != null) { sfxClipUse[pick] = Time.realtimeSinceStartup; SfxStart(clip, cat, pick); return; }
            if (pick.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                SfxEnsure(pick); sfxPend.Add(new SfxPend { cat = cat, path = pick, at = Time.realtimeSinceStartup }); return;
            }
            try
            {
                Type umm = FindTypeAny("UnityEngine.Networking.UnityWebRequestMultimedia"), at = FindTypeAny("UnityEngine.AudioType");
                if (umm == null || at == null) { SfxLog("this game build can't decode mp3/ogg - convert '" + Path.GetFileName(pick) + "' to .wav"); return; }
                object atv = Enum.Parse(at, pick.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ? "OGGVORBIS" : "MPEG");
                MethodInfo gac = null; foreach (MethodInfo m in umm.GetMethods(BindingFlags.Public | BindingFlags.Static)) { ParameterInfo[] ps = m.GetParameters(); if (m.Name == "GetAudioClip" && ps.Length == 2 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == at) { gac = m; break; } }
                if (gac == null) return;
                object req = gac.Invoke(null, new object[] { new Uri(pick).AbsoluteUri, atv });
                object dh = XGet(req, "downloadHandler");
                PropertyInfo sa = dh.GetType().GetProperty("streamAudio"); if (sa != null) sa.SetValue(dh, false, null);
                PropertyInfo cp = dh.GetType().GetProperty("compressed"); if (cp != null) cp.SetValue(dh, true, null);
                req.GetType().GetMethod("SendWebRequest", Type.EmptyTypes).Invoke(req, null);
                sfxReq = req; sfxReqPath = pick; sfxReqCat = cat; sfxReqAt = Time.realtimeSinceStartup;
            }
            catch (Exception e) { SfxLog("cannot load '" + Path.GetFileName(pick) + "': " + e.Message); }
        }

        void SfxCache(string path, object clip)
        {
            sfxClips[path] = clip; sfxClipUse[path] = Time.realtimeSinceStartup;
            if (sfxClips.Count <= 10) return;
            string old = null; float oldT = float.MaxValue;
            foreach (KeyValuePair<string, float> kv in sfxClipUse) if (kv.Key != path && !sfxNext.ContainsValue(kv.Key) && kv.Value < oldT && Time.realtimeSinceStartup - kv.Value > 40f) { old = kv.Key; oldT = kv.Value; }
            if (old != null) { UnityEngine.Object o = sfxClips[old] as UnityEngine.Object; if (o != null) UnityEngine.Object.Destroy(o); sfxClips.Remove(old); sfxClipUse.Remove(old); }
        }

        void SfxStart(object clip, string cat, string path)
        {
            GameObject go = new GameObject("SB_SFX_" + cat); UnityEngine.Object.DontDestroyOnLoad(go);
            object src = go.AddComponent(refTAS);
            PropertyInfo sb = refTAS.GetProperty("spatialBlend"); if (sb != null) sb.SetValue(src, 0f, null);
            refTAS.GetProperty("clip").SetValue(src, clip, null);
            bool micdCat = cat.StartsWith("micd_"); refTAS.GetProperty("volume").SetValue(src, Mathf.Clamp01(micdCat ? micdVol : sfxVol), null);
            float cents; sfxPitchCfg.TryGetValue(cat, out cents); float pitch = (float)Math.Pow(2.0, cents / 1200.0);
            if (Math.Abs(cents) > 0.01f) { PropertyInfo pp = refTAS.GetProperty("pitch"); if (pp != null) pp.SetValue(src, pitch, null); }
            string rvName = sfxReverb.Length > 0 ? sfxReverb : refReverb;
            if (micdCat && !micdFx) ApplyFxChain(go, 0f, 0f, 0f, "Off", 0f, 0f, 0f, 0f, 0f); else
            ApplyFxChain(go, sfxHp, sfxLp, sfxDist, rvName, sfxRevMix >= 0f ? sfxRevMix : refRevMix, sfxRevDecay >= 0f ? sfxRevDecay : refRevDecayMs,
                sfxEchoMs >= 0f ? sfxEchoMs : refEchoMs, sfxEchoMix >= 0f ? sfxEchoMix : refEchoMix, sfxEchoFb >= 0f ? sfxEchoFb : refEchoFb);
            refTAS.GetMethod("Play", Type.EmptyTypes).Invoke(src, null);
            float len = 5f; try { len = Convert.ToSingle(XGet(clip, "length")); } catch { }
            SfxLive lv = new SfxLive { go = go, src = src, cat = cat, endAt = Time.realtimeSinceStartup + len / Math.Max(0.1f, pitch) + 5f }; sfxLive.Add(lv);
            SfxLog("playing '" + Path.GetFileName(path) + "' (" + cat + ", " + len.ToString("F1", CultureInfo.InvariantCulture) + " s" + (Math.Abs(cents) > 0.01f ? ", " + cents.ToString("F0", CultureInfo.InvariantCulture) + " cents" : "") + ")");
        }

        float sfxCrowdLast = -99f, sfxCrowdFireAt; string sfxCrowdFireCat = "";
        void SfxCrowdNow(string cat)
        {
            if (!sfxOn || !sfxCrowd || cat.Length == 0) return;
            float now = Time.realtimeSinceStartup;
            if (now - sfxCrowdLast < 4f) { SfxLog("crowd: '" + cat + "' skipped (another crowd reaction just played)"); return; }
            sfxCrowdLast = now; sfxCrowdFireCat = cat; sfxCrowdFireAt = now + (cat == "crowd_cheer" ? 0f : 0f);
            if (sfxCrowdFireAt <= now) { sfxCrowdFireCat = ""; SfxPlay(cat); }
        }

        int SfxBall()   // 1 = home has the ball, 2 = away
        {
            if (MusFlag("IsHomeTeamOnOffense")) return 1;
            if (MusFlag("IsHomeTeamOnDefense")) return 2;
            if (sbSc == null) return 0;
            bool h = SbOn(XGet(sbSc, "homePossessionIndicator_GO"), XGet(sbSc, "homePossessionIndicator_Img"));
            bool a = SbOn(XGet(sbSc, "awayPossessionIndicator_GO"), XGet(sbSc, "awayPossessionIndicator_Img"));
            return h && !a ? 1 : a && !h ? 2 : 0;
        }

        bool SfxSacked()
        {
            try
            {
                Type am = FindTypeAny("AudioManager"); if (am == null) return false;
                FieldInfo sf = am.GetField("self", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic); object inst = sf == null ? null : sf.GetValue(null);
                object comm = inst == null ? null : XGet(inst, "commentary"); object v = comm == null ? null : XGet(comm, "sacked");
                return v is bool && (bool)v;
            }
            catch { return false; }
        }

        int sfxOffAtSnap; float sfxSnapAt, sfxNextSack; bool sfxSackLatch, sfxClassifyPend, sfxPassLatch, sfxFgLatch, sfxTurnLatch, sfxStLatch;

        // what just happened on the play, from the home team's side, using the game's own flags the instant the play ends:
        // bad for home -> crowd_negative, bad for away -> crowd_positive, home defensive INT -> crowd_cheer
        void SfxClassify(float now)
        {
            sfxClassifyPend = false;
            int O = sfxOffAtSnap; if (O == 0) { SfxLog("play result: which team had the ball is unknown - no crowd reaction"); return; }
            if (MusFlag("PET_IsTouchdown")) return;                        // touchdowns have their own reaction
            if (MusPenOnPlay()) return;                                    // the referee's call gets the crowd instead
            if (sfxNativeCrowdAt >= sfxSnapAt) { SfxLog("play result: the game's own crowd already reacted (" + sfxNativeCrowdKind + ") - none added"); return; }
            bool turn = sfxTurnLatch || MusFlag("IsTurnover"), inc = MusFlag("PET_IsIncomplete");
            string ev = "";
            if (sfxFgLatch) { if (!MusFlag("PET_IsMadeFG") && !MusFlag("PET_IsTouchdown")) ev = "missed field goal"; }
            else if (sfxStLatch) { }                                       // punts and kickoffs: no reaction
            else if (turn) ev = sfxPassLatch && !inc ? "" : "fumble";   // interceptions: the game cheers / groans itself
            // sacks: the game plays its own crowd sound, so none is added here
            else if (inc && sfxCrowdInc) ev = "incomplete pass";
            if (ev.Length == 0) return;
            string cat = O == 1 ? "crowd_negative" : (ev == "interception" ? "crowd_cheer" : "crowd_positive");
            SfxLog("play result: " + ev + " (" + (O == 1 ? "home" : "away") + " offense) -> " + cat);
            sfxCrowdFireCat = cat; sfxCrowdFireAt = now + Math.Max(0f, sfxCrowdDelay);
        }

        float sfxWhistleLast = -99f; bool sfxTdTurn; static string sfxAwayTdBoo = "native", sfxAwayBig = "negative"; static float sfxAwayBigYards = -1f, sfxAwayBigAir = -1f; internal bool paCatchOn = true;
        // plays the game's own longest "crowd disappointed" clip (the long drawn-out groan used for a dropped pass) through the game's own crowd source
        bool SfxNativeBoo()
        {
            try
            {
                Type am = FindTypeAny("AudioManager"); if (am == null) return false;
                FieldInfo sf = am.GetField("self", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic); object inst = sf == null ? null : sf.GetValue(null);
                object ca = inst == null ? null : XGet(inst, "crowdAudio"); if (ca == null) return false;
                Array arr = XGet(ca, "crowdDisappointed") as Array; object src = XGet(ca, "crowdCallouts"); if (arr == null || arr.Length == 0 || src == null) return false;
                object best = null; float bestLen = -1f;
                foreach (object c in arr) { if (c == null) continue; float len = Convert.ToSingle(XGet(c, "length")); if (len > bestLen) { bestLen = len; best = c; } }
                if (best == null) return false;
                float vol = 1f; try { vol = Convert.ToSingle(XGet(ca, "crowdVolume")); } catch { }
                src.GetType().GetProperty("volume").SetValue(src, vol, null);
                src.GetType().GetProperty("clip").SetValue(src, best, null);
                FieldInfo st = ca.GetType().GetField("stopCrowdCallout", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public); if (st != null) st.SetValue(ca, false);
                src.GetType().GetMethod("Play", Type.EmptyTypes).Invoke(src, null);
                SfxLog("away touchdown: the game's own long groan (" + bestLen.ToString("F1", CultureInfo.InvariantCulture) + " s)");
                return true;
            }
            catch (Exception e) { SfxLog("away touchdown groan failed: " + e.Message); return false; }
        }
        // sfx_test touchdown+song   plays the listed sounds together, right now: whistle, touchdown, third_down, crowd_negative, crowd_positive, crowd_cheer, and "song" (the music touchdown song)
        void SfxTest(string arg, float now)
        {
            SfxLog("test: " + arg);
            foreach (string part in arg.Split(new[] { ',', '+', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string c = part.Trim().ToLowerInvariant();
                if (c == "song") { MusTestSong(now); continue; }
                if (c == "bell") c = "third_down"; if (c == "horn") c = "touchdown";
                if (Array.IndexOf(sfxCats, c) < 0) { SfxLog("test: unknown sound '" + part + "' (use: " + string.Join(", ", sfxCats) + ", song)"); continue; }
                SfxPlay(c);
            }
        }
        void SfxWhistleOnce()
        {
            float now = Time.realtimeSinceStartup;
            if (!sfxOn || !sfxWhistle || now - sfxWhistleLast < 4f) return;
            sfxWhistleLast = now; SfxPlay("whistle");
        }

        string SfxDd() { return sbSc == null ? "" : SbTxtOf(XGet(sbSc, "downAndDistance_Txt") as Component).Trim(); }
        string sfxDdAtSnap = ""; bool sfxBellWatch; float sfxWatchAt, sfxWatchEnd;

        bool SfxHomeOnD()
        {
            if (MusFlag("IsHomeTeamOnDefense")) return true;
            if (MusFlag("IsHomeTeamOnOffense")) return false;
            if (sbSc == null) return false;
            bool h = SbOn(XGet(sbSc, "homePossessionIndicator_GO"), XGet(sbSc, "homePossessionIndicator_Img"));
            bool a = SbOn(XGet(sbSc, "awayPossessionIndicator_GO"), XGet(sbSc, "awayPossessionIndicator_Img"));
            return a && !h;
        }

        void SfxPoll()
        {
            float now = Time.realtimeSinceStartup;
            if (!sfxOn || !refInMatch) { for (int i = sfxLive.Count - 1; i >= 0; i--) { if (sfxLive[i].go != null) UnityEngine.Object.Destroy(sfxLive[i].go); } sfxLive.Clear(); sfxWhistlePend = sfxTdPend = sfxBellPend = false; return; }
            bool act = MusFlag("IsPlayActive"), gap = MusFlag("IsPlayOver") && !act;
            if (refTAS == null) refTAS = FindType("UnityEngine.AudioSource"); if (refTAC == null) refTAC = FindType("UnityEngine.AudioClip");
            SfxPrep(now); SfxDecPoll(now);
            if (sfxTestPending.Length > 0) { string tp = sfxTestPending; sfxTestPending = ""; SfxTest(tp, now); }
            // mp3/ogg that was being decoded
            if (sfxReq != null && XGet(sfxReq, "isDone") is bool && (bool)XGet(sfxReq, "isDone"))
            {
                object clip = null; try { if (Convert.ToString(XGet(sfxReq, "result")) == "Success") clip = XGet(XGet(sfxReq, "downloadHandler"), "audioClip"); } catch { }
                string rp = sfxReqPath, rc = sfxReqCat; sfxReq = null;
                if (clip != null && (clip as UnityEngine.Object) != null) { SfxCache(rp, clip); if (now - sfxReqAt < 8f) SfxStart(clip, rc, rp); } else SfxLog("couldn't decode '" + Path.GetFileName(rp) + "'");
            }
            // the ball is snapped: the 3rd-down bell ends quickly; scores are remembered for the touchdown check
            if (act && !sfxPrevAct) { sfxHomeSnap = MusScore("homeScore_Txt"); sfxAwaySnap = MusScore("awayScore_Txt"); sfxBellWatch = false; sfxDdAtSnap = SfxDd(); sfxOffAtSnap = SfxBall(); sfxSnapAt = now; sfxSackLatch = false; sfxClassifyPend = false; sfxCrowdFireCat = ""; sfxPassLatch = MusFlag("IsPass") || MusFlag("IsPassOrRPO"); sfxFgLatch = MusFlag("IsFG"); sfxTurnLatch = false; sfxStLatch = MusFlag("IsSpecialTeamsPlay"); foreach (SfxLive lv in sfxLive) if (lv.cat == "third_down" && lv.stopAt < 0f) { lv.stopAt = now + Math.Max(0.05f, sfxBellFade); lv.fadeFrom = now; } }
            // the play just ended
            if (!act && sfxPrevAct) { sfxEndAt = now; sfxWhistlePend = sfxWhistle || sfxTd || sfxCrowd; sfxClassifyPend = sfxCrowd && sfxCrowdPlays; }
            if (act) { if (MusFlag("IsTurnover")) sfxTurnLatch = true; if (MusFlag("IsPass")) sfxPassLatch = true; if (MusFlag("IsFG")) sfxFgLatch = true; if (now >= sfxNextSack) { sfxNextSack = now + 0.1f; if (SfxSacked()) sfxSackLatch = true; } }
            if (sfxClassifyPend && !act && now >= sfxEndAt + 0.15f) { if (!sfxSackLatch && SfxSacked()) sfxSackLatch = true; SfxClassify(now); }
            if (catchPendCat.Length > 0 && now >= catchPendAt) { string cp = catchPendCat; catchPendCat = ""; if (sfxNativeCrowdAt >= catchStartAt) SfxLog("away big catch: the game's own crowd reacted - none added"); else { SfxLog("away big catch (air " + catchAir.ToString("F1", CultureInfo.InvariantCulture) + ") -> " + cp); SfxCrowdNow(cp); } }
            if (sfxCrowdFireCat.Length > 0 && now >= sfxCrowdFireAt) { string cc = sfxCrowdFireCat; sfxCrowdFireCat = ""; if (now - sfxCrowdLast >= 4f) { sfxCrowdLast = now; SfxPlay(cc); } }
            sfxPrevAct = act;
            if (sfxWhistlePend && now >= sfxEndAt + sfxWhistleDelay)
            {
                sfxWhistlePend = false; bool td = MusFlag("PET_IsTouchdown");
                if (td && (sfxTd || sfxCrowd)) { sfxTdPend = true; sfxTdAt = now; sfxTdTurn = sfxTurnLatch && !sfxStLatch; }
                if (sfxWhistle && (!td || sfxWhistleTd)) SfxWhistleOnce();
            }
            if (sfxTdPend && now - sfxTdAt >= sfxTdDelay && !(MusRefBusy(now) && now - sfxTdAt < 20f))
            {
                sfxTdPend = false;
                // the offense scored unless the ball changed hands on the play (interception / fumble return)
                int sh = MusScore("homeScore_Txt"), sa = MusScore("awayScore_Txt"); bool scoreMoved = sh > sfxHomeSnap || sa > sfxAwaySnap;
                // kickoff / punt returns: the ball never "changes hands" in the game's flags, so the receiving team scored; when the score has already updated it decides
                bool homeScored = scoreMoved ? sh > sfxHomeSnap : (sfxOffAtSnap == 0 ? true : ((sfxOffAtSnap == 1) != (sfxTdTurn || sfxStLatch)));
                SfxLog("touchdown by the " + (homeScored ? "home" : "away") + " team" + (sfxOffAtSnap == 0 ? " (assumed)" : "")); sfxTdHomeLast = homeScored; sfxTdDecidedAt = now;
                if (sfxTd && (homeScored || !sfxHomeTdOnly)) SfxPlay("touchdown");
                if (homeScored && sfxNativeCrowdAt < sfxSnapAt) { sfxCrowdLast = -99f; SfxCrowdNow("crowd_cheer"); } else if (homeScored) SfxLog("touchdown: the game's own crowd already cheered - none added");
                else if (sfxNativeCrowdAt < sfxSnapAt && sfxAwayTdBoo != "off") { sfxCrowdLast = -99f; if (sfxAwayTdBoo == "negative" || !SfxNativeBoo()) SfxCrowdNow("crowd_negative"); }
            }
            // the huddle breaks (the next play is chosen): 3rd down with the home team on defense -> bell, until the ball is snapped
            if (sfxPrevGap && !gap && !act && sfxBell) { sfxBellWatch = true; sfxWatchAt = now + sfxBellDelay; sfxWatchEnd = now + 15f; }
            sfxPrevGap = gap;
            if (sfxBellWatch && now > sfxWatchEnd) sfxBellWatch = false;
            if (sfxBellWatch && now >= sfxWatchAt)
            {
                string dd = SfxDd();
                // the board shows the down of the play that just ended until the new one is chosen, so it has to have changed
                if (dd.Length > 0 && dd != sfxDdAtSnap && System.Text.RegularExpressions.Regex.IsMatch(dd, @"^3(rd|RD)?\b"))
                {
                    sfxBellWatch = false;
                    if (SfxHomeOnD()) { SfxLog("3rd down coming up, home team on defense ('" + dd + "', was '" + sfxDdAtSnap + "')"); SfxPlay("third_down"); }
                    else SfxLog("3rd down ('" + dd + "') but the home team has the ball - no bell");
                }
            }
            for (int i = sfxLive.Count - 1; i >= 0; i--)
            {
                SfxLive lv = sfxLive[i];
                if (lv.go == null || now >= lv.endAt || (lv.stopAt >= 0f && now >= lv.stopAt)) { if (lv.go != null) UnityEngine.Object.Destroy(lv.go); sfxLive.RemoveAt(i); continue; }
                if (lv.stopAt >= 0f) { float k = Mathf.Clamp01((lv.stopAt - now) / Math.Max(0.05f, lv.stopAt - lv.fadeFrom)); refTAS.GetProperty("volume").SetValue(lv.src, Mathf.Clamp01(sfxVol) * k, null); }
            }
        }

        // ================================================================ PA announcer (v1.21.0)
        // After every play the announcer reads one call built from the short clips in the referee folder (pa_*.wav, see pa_clips_v3.csv).
        // What happened comes from the game's flags (latched during the play) plus the game's play text; jersey numbers come from the numbers the play text
        // shows ("#19 NAME") and are remembered by name. A clip that is not recorded is just skipped (hype falls back to neutral).
        static bool paOn = true, paHype = true, paNumbers = true; static float paHypeMin = 8f, paBigPlay = 20f, paWait = 6f; static string paTestPending = ""; static bool paErrOnce;
        static readonly Dictionary<string, int> paNums = new Dictionary<string, int>();
        class PaEv
        {
            public string kind = "", why = ""; public bool offHome, good, first;      // offHome: the team that had the ball (for returns: the returning team); good: the outcome is good for the home team
            public int yards = int.MinValue, carrier = -1, passer = -1, receiver = -1, defender = -1, target = -1, kicker = -1, returner = -1, yardline = -1, dist = -1; public string kickerName = "", defName = "", stopName = "", recName = ""; public bool hurry;
        }
        const string PaNameRx = @"([A-Z][A-Z'’.\-]*(?: [A-Z][A-Z'’.\-]*)+)";
        static readonly System.Text.RegularExpressions.Regex paNumRx = new System.Text.RegularExpressions.Regex(@"#(\d{1,2})\s+" + PaNameRx + @"\s*\(");

        static void PaLearn(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (System.Text.RegularExpressions.Match m in paNumRx.Matches(text))
            {
                int n; if (!int.TryParse(m.Groups[1].Value, out n)) continue;
                if (paNums.Count > 4000) paNums.Clear();
                paNums[m.Groups[2].Value.Trim()] = n; PaNoteName(n, m.Groups[2].Value.Trim());
            }
        }
        static int PaNumOf(string name) { int n; if (!string.IsNullOrEmpty(name) && paNums.TryGetValue(name.Trim(), out n)) { PaNoteName(n, name.Trim()); return n; } return -1; }

        // ---- spoken player names (pa_names 1): "Pass by Joseph Abatangelo complete to Jordan Salerno" instead of jersey numbers ----
        // clips: audio/AxisFirstNames/fn_<index>_<First>.wav and audio/AxisLastNames/ln_<index>_<Last>.wav (a suffix such as "Jr." or "III" is part of the last-name clip); no clip = the jersey number is said instead
        static bool paNames = true, paNamesLog = true; static string paFnCfg = "", paLnCfg = "", paFnDir = "", paLnDir = "", paNamesScanned = "";
        static readonly Dictionary<string, string> paFnMap = new Dictionary<string, string>(), paLnMap = new Dictionary<string, string>();
        static readonly Dictionary<int, string> paNameOfNum = new Dictionary<int, string>(); static readonly Dictionary<int, float> paNameAt = new Dictionary<int, float>(); static readonly HashSet<int> paNameAmb = new HashSet<int>();
        static int paNameLogs;
        // the jersey number of a name was just seen: remember who wears it (two different names on one number within seconds = not sure who is meant, so the number is said)
        static void PaNoteName(int n, string name)
        {
            float now = Time.realtimeSinceStartup; string old; float at;
            if (paNameOfNum.TryGetValue(n, out old) && paNameAt.TryGetValue(n, out at))
            {
                if (now - at >= 6f) paNameAmb.Remove(n); else if (old != name) paNameAmb.Add(n);
            }
            paNameOfNum[n] = name; paNameAt[n] = now;
        }
        static string PaNormName(string s) { s = s.ToLowerInvariant().Replace('\u2019', '\'').Replace('\u2018', '\''); return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim(); }
        static void PaScanNames()
        {
            string key = paFnDir + "|" + paLnDir; if (key == paNamesScanned || paFnDir.Length == 0) return; paNamesScanned = key;
            paFnMap.Clear(); paLnMap.Clear();
            for (int pass = 0; pass < 2; pass++)
            {
                string d = pass == 0 ? paFnDir : paLnDir; Dictionary<string, string> map = pass == 0 ? paFnMap : paLnMap;
                try
                {
                    if (!Directory.Exists(d)) continue;
                    foreach (string f in Directory.GetFiles(d, "*.wav"))
                    {
                        string stem = Path.GetFileNameWithoutExtension(f); System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(stem, @"^(?:fn|ln)_\d+_(.+)$");
                        if (m.Success) map[PaNormName(m.Groups[1].Value)] = stem;
                    }
                }
                catch { }
            }
        }
        static readonly string[] paSuffixes = { "jr.", "sr.", "ii", "iii", "iv", "v", "jr", "sr" };
        // the first and last name clips for a jersey number (null = use the number)
        static List<string> PaNameClips(int n)
        {
            string full; if (!paNameOfNum.TryGetValue(n, out full) || paNameAmb.Contains(n)) return null;
            return PaNameClipsFull(full);
        }
        static List<string> PaNameClipsFull(string full)
        {
            if (!paNames || string.IsNullOrEmpty(full)) return null; PaScanNames(); if (paFnMap.Count == 0 || paLnMap.Count == 0) return null;
            string[] tk = full.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); if (tk.Length < 2) return null;
            for (int cut = 1; cut <= 2 && cut < tk.Length; cut++)
            {
                string first = PaNormName(string.Join(" ", tk, 0, cut)), last = PaNormName(string.Join(" ", tk, cut, tk.Length - cut)), fs, ls;
                if (!paFnMap.TryGetValue(first, out fs)) continue;
                if (paLnMap.TryGetValue(last, out ls)) { return new List<string> { fs, ls }; }
                string[] lt = last.Split(' '); if (lt.Length > 1 && Array.IndexOf(paSuffixes, lt[lt.Length - 1]) >= 0 && paLnMap.TryGetValue(string.Join(" ", lt, 0, lt.Length - 1), out ls)) return new List<string> { fs, ls };
            }
            if (paNamesLog && paNameLogs++ < 40) { if (selfInst != null) { string f1 = PaNormName(tk[0]), l1 = PaNormName(string.Join(" ", tk, 1, tk.Length - 1)); selfInst.PaLog("names: no clip for " + (paFnMap.ContainsKey(f1) ? "" : "FIRST name '" + tk[0] + "' ") + (paLnMap.ContainsKey(l1) ? "" : "LAST name '" + string.Join(" ", tk, 1, tk.Length - 1) + "' ") + "(" + full + ") - saying the number"); } }
            return null;
        }
        void PaLog(string m) { Logger.LogInfo("SCOREBUG pa: " + m); }

        // the clip to use: the hype version when asked for and recorded, otherwise the neutral one (or whichever exists)
        static string PaPick(string name, bool hype)
        {
            if (hype && paHype && RefHave(name + "_h")) return name + "_h";
            if (RefHave(name)) return name;
            if (RefHave(name + "_h")) return name + "_h";
            return null;
        }
        static bool PaSeg(List<string> l, string name, bool hype) { string p = PaPick(name, hype); if (p == null) return false; l.Add(p); return true; }
        static bool PaNumber(List<string> l, int n, bool hype)
        {
            if (n < 0 || n > 99) return false;
            List<string> t = new List<string>();
            if (n <= 19 || n % 10 == 0) t.Add("pa_num_" + n); else { t.Add("pa_num_" + (n / 10 * 10) + "_lead"); t.Add("pa_num_" + (n % 10)); }
            List<string> o = new List<string>();
            foreach (string c in t) { string p = PaPick(c, hype); if (p == null) return false; o.Add(p); }
            l.AddRange(o); return true;
        }
        static bool PaYards(List<string> l, int n, bool hype, bool forceLabel = false)
        {
            if (!PaNumber(l, n, hype)) return false;
            if (paYardLabels || forceLabel) PaSeg(l, n == 1 ? "pa_yard" : "pa_yards", hype); return true;
        }
        // a jersey number: the referee's spoken word "Number" (num_number) first, when that clip exists
        static bool PaJersey(List<string> l, int n, bool hype)
        {
            List<string> nm = PaNameClips(n); if (nm != null) { l.AddRange(nm); if (paNamesLog && paNameLogs++ < 40) { if (selfInst != null) selfInst.PaLog("names: #" + n + " " + paNameOfNum[n] + " -> " + nm[0] + " + " + nm[1]); } return true; }
            List<string> tmp = new List<string>(); if (!PaNumber(tmp, n, hype)) return false;
            if (RefHave("num_number")) l.Add("num_number");
            l.AddRange(tmp); return true;
        }
        // last name only (hurry-up calls); the jersey number when there is no name clip
        static bool PaWhoLast(List<string> l, int num, bool hype)
        {
            if (num < 0) return false; List<string> nm = PaNameClips(num); if (nm != null) { l.Add(nm[1]); return true; }
            return paNumbers && PaJersey(l, num, hype);
        }
        // last name only from a full name (falls back to the jersey number)
        static bool PaWhoLastName(List<string> l, string full, int num, bool hype)
        {
            List<string> nm = PaNameClipsFull(full); if (nm != null) { l.Add(nm[1]); return true; }
            return PaWhoLast(l, num, hype);
        }
        // a player by full name (clips) when the name clips exist, otherwise by jersey number
        static bool PaWho(List<string> l, string full, int num, bool hype)
        {
            List<string> nm = PaNameClipsFull(full); if (nm != null) { l.AddRange(nm); if (paNamesLog && paNameLogs++ < 60 && selfInst != null) selfInst.PaLog("names: " + full + " -> " + nm[0] + " + " + nm[1]); return true; }
            return paNumbers && num >= 0 && PaJersey(l, num, hype);
        }
        static bool PaSegWho(List<string> l, string seg, string full, int num, bool hype, bool whoFirst)
        {
            string p = PaPick(seg, hype); if (p == null) return false;
            List<string> tmp = new List<string>(); if (!PaWho(tmp, full, num, hype)) return false;
            if (whoFirst) { l.AddRange(tmp); l.Add(p); } else { l.Add(p); l.AddRange(tmp); }
            return true;
        }
        // "segment + number" only when both exist; otherwise nothing is added
        static bool PaSegNum(List<string> l, string seg, int num, bool hype, bool numberFirst)
        {
            if (!paNumbers || num < 0) return false;
            string p = PaPick(seg, hype); if (p == null) return false;
            List<string> tmp = new List<string>(); if (!PaJersey(tmp, num, hype)) return false;
            if (numberFirst) { l.AddRange(tmp); l.Add(p); } else { l.Add(p); l.AddRange(tmp); }
            return true;
        }

        // the segment with its number when the number is known, otherwise just the segment
        static void PaSegNumOr(List<string> l, string seg, int num, bool hype, bool numberFirst) { if (!PaSegNum(l, seg, num, hype, numberFirst)) PaSeg(l, seg, hype); }

        static RefCall PaCompose(PaEv e)
        {
            RefCall c = new RefCall { why = "PA " + e.kind + (e.why.Length > 0 ? " (" + e.why + ")" : "") };
            List<string> l = c.clips; bool off = e.offHome; bool h = e.good;
            switch (e.kind)
            {
                case "rush": case "pass":
                    {
                        if (e.yards == int.MinValue) return null;
                        int y = e.yards;
                        if (e.hurry)      // hurry-up: "[QB last] complete to [receiver last]." / "[runner last] on the carry." - short enough to keep up
                        {
                            bool hz = y < 0 ? !off : (off && y >= paHypeMin); List<string> t = new List<string>(); bool said = false;
                            if (e.kind == "rush") { if (PaWhoLast(t, e.carrier, hz)) { l.AddRange(t); said = PaSeg(l, "pa_ball_carrier", hz); } }
                            else if (PaWhoLast(t, e.passer, hz)) { List<string> t2 = new List<string>(); if (PaPick("pa_complete_to", hz) != null && PaWhoLast(t2, e.receiver, hz)) { l.AddRange(t); PaSeg(l, "pa_complete_to", hz); l.AddRange(t2); said = true; } }
                            if (said)
                            {
                                if (paHurryYards && y != 0) { PaSeg(l, y < 0 ? "pa_loss_of" : "pa_gain_of", hz); PaYards(l, Math.Abs(y), hz); }
                                if (e.first) PaSeg(l, "pa_first_down", off);
                                break;
                            }
                        }
                        if (y == 0)
                        {
                            bool hz = !off;   // a stop is the defense's moment; the voice follows the hype side
                            if (e.kind == "rush") PaSegNumOr(l, "pa_ball_carrier", e.carrier, hz, true);
                            else { PaSegNum(l, "pa_pass_by", e.passer, hz, false); PaSegNum(l, "pa_complete_to", e.receiver, hz, false); }
                            PaSeg(l, "pa_no_gain", hz);
                        }
                        else
                        {
                            bool loss = y < 0; int a = Math.Abs(y); bool hy = loss ? !off : (off && y >= paHypeMin);
                            if (!loss && off && y >= paBigPlay) PaSeg(l, "pa_big_play_h", true);
                            if (e.kind == "rush") PaSegNumOr(l, "pa_ball_carrier", e.carrier, hy, true);
                            else { PaSegNum(l, "pa_pass_by", e.passer, hy, false); PaSegNum(l, "pa_complete_to", e.receiver, hy, false); }
                            PaSeg(l, loss ? "pa_loss_of" : "pa_gain_of", hy);
                            if (!PaYards(l, a, hy)) return null;
                            string tv = loss && e.kind == "rush" && e.stopName.Length > 0 ? PaVariant("pa_TFL", hy) : null; if (tv != null) { List<string> st = new List<string>(); if (PaWho(st, e.stopName, -1, hy)) { l.AddRange(st); l.Add(tv); } }
                        }
                        if (e.first) PaSeg(l, "pa_first_down", off);
                        break;
                    }
                case "sack":
                    {
                        if (e.yards == int.MinValue) return null;
                        bool hy = !off;
                        if (e.hurry && e.stopName.Length > 0)      // hurry-up: "[last name] [sack clip]. Loss of [#]."
                        {
                            string hv = PaVariant("pa_sack", hy); List<string> st = new List<string>();
                            if (hv != null && PaWhoLastName(st, e.stopName, -1, hy)) { l.AddRange(st); l.Add(hv); PaSeg(l, "pa_loss_of", hy); if (PaYards(l, Math.Abs(e.yards), hy)) break; l.Clear(); }
                        }
                        PaSegNum(l, "pa_sacked_for", e.passer, hy, true);
                        if (!l.Contains("pa_sacked_for") && !l.Contains("pa_sacked_for_h")) { if (!PaSeg(l, "pa_sacked_for", hy)) return null; }
                        if (!PaYards(l, Math.Abs(e.yards), hy)) return null;
                        string sv = e.stopName.Length > 0 ? PaVariant("pa_sack", hy) : null; if (sv != null) { List<string> st = new List<string>(); if (PaWho(st, e.stopName, -1, hy)) { l.AddRange(st); l.Add(sv); } }
                        break;
                    }
                case "incomplete":
                    {
                        bool hy = !off;
                        if (e.hurry)      // hurry-up: "Incomplete, intended for [target last]."
                        {
                            List<string> tg = new List<string>();
                            if (e.target >= 0 && PaPick("pa_incomplete_intended", hy) != null && PaWhoLast(tg, e.target, hy)) { PaSeg(l, "pa_incomplete_intended", hy); l.AddRange(tg); } else PaSeg(l, "pa_incomplete", hy);
                            break;
                        }
                        if (e.target >= 0 && PaSegNum(l, "pa_incomplete_intended", e.target, hy, false))   // both sides: who it was meant for and who was in coverage (the voice follows the hype side)
                        {
                            if (e.defender >= 0) { List<string> t2 = new List<string>(); if (PaJersey(t2, e.defender, hy)) { l.AddRange(t2); PaSeg(l, "pa_on_coverage", hy); } }
                        }
                        else PaSeg(l, "pa_incomplete", hy);
                        break;
                    }
                case "int":
                    {
                        bool hy = !off;
                        bool haveDef = e.defender >= 0 || e.defName.Length > 0;
                        if (e.hurry && haveDef && PaPick("pa_intercepted_by", hy) != null)      // hurry-up: "[QB last] intercepted by [last]."
                        {
                            List<string> q = new List<string>(), d = new List<string>();
                            if (PaWhoLast(q, e.passer, hy) && PaWhoLastName(d, e.defName, e.defender, hy)) { l.AddRange(q); PaSeg(l, "pa_intercepted_by", hy); l.AddRange(d); break; }
                        }
                        if (e.passer >= 0 && haveDef && PaPick("pa_pass_by", hy) != null && PaPick("pa_intercepted_by", hy) != null)      // the full call for both teams (no separate "INTERCEPTED!" first)
                        { PaSegNum(l, "pa_pass_by", e.passer, hy, false); PaSegWho(l, "pa_intercepted_by", e.defName, e.defender, hy, false); }
                        else { PaSeg(l, "pa_interception", hy); if (haveDef) PaSegWho(l, "pa_intercepted_by", e.defName, e.defender, hy, false); }
                        break;
                    }
                case "fumble_off": case "fumble_def":
                    {
                        PaSeg(l, e.kind == "fumble_off" ? "pa_fumble_offense" : "pa_fumble_defense", h);
                        string rv = e.recName.Length > 0 ? PaVariant("pa_fum_rec", h) : null;      // "[First] [Last] with the recovery" (pa_fum_rec_1, pa_fum_rec_1_h, ...)
                        if (rv != null) { List<string> rt = new List<string>(); if (PaWho(rt, e.recName, PaNumOf(e.recName), h)) { l.AddRange(rt); l.Add(rv); } }
                        break;
                    }
                case "td": PaSeg(l, "pa_touchdown", h); break;
                case "safety": PaSeg(l, "pa_safety", h); break;
                case "tod": PaSeg(l, "pa_turnover_on_downs", h); break;
                case "blocked": PaSeg(l, "pa_blocked_kick", h); break;
                case "fg_good":
                    if (e.dist >= 0 && RefHave("pa_good_from")) { PaWho(l, e.kickerName, e.kicker, h); PaSeg(l, "pa_good_from", h); PaYards(l, e.dist, h, true); }
                    else PaSeg(l, "pa_fg_good", h);
                    break;
                case "fg_no_good": PaSeg(l, "pa_fg_no_good", h); break;
                case "xp_good":
                    if (h && e.kicker >= 0 && RefHave("pa_xp_by_h") && RefHave("pa_is_good_h")) { PaSegNum(l, "pa_xp_by", e.kicker, true, false); PaSeg(l, "pa_is_good", true); }
                    else PaSeg(l, "pa_xp_good", h);
                    break;
                case "xp_no_good": PaSeg(l, "pa_xp_no_good", h); break;
                case "two_good": PaSeg(l, "pa_two_point_good", h); break;
                case "two_no_good": PaSeg(l, "pa_two_point_no_good", h); break;
                case "touchback": PaSeg(l, "pa_touchback", h); break;
                case "punt_oob": case "punt_downed":
                    {
                        string nm = e.kind == "punt_oob" ? "pa_punt_out_of_bounds" : "pa_punt_downed";
                        if (e.yardline >= 1 && PaPick(nm + "_at", h) != null && (!paYardLabels || RefHave("pa_yard_line")))      // "[Punt downed at the] [#] [yard line]" like a fair catch
                        { List<string> t = new List<string>(); if (PaNumber(t, e.yardline, h)) { PaSeg(l, nm + "_at", h); l.AddRange(t); if (paYardLabels) PaSeg(l, "pa_yard_line", h); break; } }
                        if (e.yardline >= 1 && paPuntPlainAt && (!paYardLabels || RefHave("pa_yard_line")))      // only the plain clip exists and it ends "... at the": the number follows it
                        { List<string> t2 = new List<string>(); if (PaNumber(t2, e.yardline, h) && PaSeg(l, nm, h)) { l.AddRange(t2); if (paYardLabels) PaSeg(l, "pa_yard_line", h); break; } }
                        if (!PaSeg(l, nm, h)) return null; break;
                    }
                case "faircatch":
                    if (e.yardline < 0 || !RefHave("pa_fair_catch_at") || (paYardLabels && !RefHave("pa_yard_line"))) return null;
                    PaSeg(l, "pa_fair_catch_at", h); if (!PaNumber(l, e.yardline, h)) return null; if (paYardLabels) PaSeg(l, "pa_yard_line", h);
                    break;
                case "return":
                    {
                        if (e.yards == int.MinValue) return null;
                        int y = e.yards; bool loss = y < 0, hy = loss ? !off : (off && y >= paHypeMin);
                        if (y == 0) { PaSeg(l, "pa_no_gain", !off); break; }
                        if (!loss && off && y >= paBigPlay) PaSeg(l, "pa_big_play_h", true);
                        PaSegNumOr(l, "pa_on_the_return", e.returner, hy, true);
                        PaSeg(l, loss ? "pa_loss_of" : "pa_gain_of", hy);
                        if (!PaYards(l, Math.Abs(y), hy)) return null;
                        break;
                    }
                default: return null;
            }
            return l.Count == 0 ? null : c;
        }

        // 2nd & 13 after 1st & 10: the distance left shrank by the gain (works when the series continues)
        static int PaYardsFromDd(string[] segs, string body)
        {
            System.Text.RegularExpressions.RegexOptions ic = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            System.Text.RegularExpressions.Match m1 = System.Text.RegularExpressions.Regex.Match(segs.Length > 1 ? segs[1] : "", @"(\d)(?:st|nd|rd|th)\s*&\s*(\d+)", ic);
            System.Text.RegularExpressions.Match m2 = System.Text.RegularExpressions.Regex.Match(body, @"Next:\s*(\d)(?:st|nd|rd|th)\s*&\s*(\d+)", ic);
            if (!m1.Success || !m2.Success) return int.MinValue;
            int d1 = int.Parse(m1.Groups[1].Value), y1 = int.Parse(m1.Groups[2].Value), d2 = int.Parse(m2.Groups[1].Value), y2 = int.Parse(m2.Groups[2].Value);
            return d2 == d1 + 1 ? y1 - y2 : int.MinValue;
        }
        // the play call before the snap: "Second and thirteen, from their own thirty-two yard line."  spot: 0 = unknown, 1 = own territory, 2 = opponent's, 3 = midfield
        static RefCall PaComposeSetup(int down, int dist, bool goal, int spot, int yl)
        {
            RefCall c = new RefCall { why = "PA setup " + down + (goal ? " & goal" : " & " + dist) + (spot > 0 ? " spot " + spot + "/" + yl : "") };
            List<string> l = c.clips;
            if (down < 1 || down > 4 || !PaSeg(l, "pa_down_" + down, false)) return null;
            PaSeg(l, "pa_and", false);
            if (goal) { if (!PaSeg(l, "pa_goal", false)) return null; }
            else if (!PaNumber(l, dist, false)) return null;
            if (spot == 3) PaSeg(l, "pa_midfield", false);
            else if (spot == 1 || spot == 2) { List<string> t = new List<string>(); if (PaPick(spot == 1 ? "pa_from_own" : "pa_from_opp", false) != null && PaNumber(t, yl, false)) { PaSeg(l, spot == 1 ? "pa_from_own" : "pa_from_opp", false); l.AddRange(t); if (paYardLabels) PaSeg(l, "pa_yard_line", false); } }
            return c;
        }

        // ---- reading the play
        int paOff; bool paPrevTd, paPrevGap, paSetupOn = true, paChosenDone = true, paChosenLogged, paPrevActChosen, paWasIn, paRosterTried, paSafety; float paChosenUntil, paRosterAt; int paYtg = -1; float paSnapAt, paEndAt; bool paPrevAct, paPend, paCap, paTd, paInc, paMadeFG, paSack, paTurn, paFg, paSt, paPass, paPenCap; string paDd = "", paLastKey = "", paOnceWarn = "";
        static string PaTextKey(string t) { int f = t.IndexOf("FLAG:"); string s = f >= 0 ? t.Substring(0, f) : t; return s.Length > 240 ? s.Substring(0, 240) : s; }
        static int PaYardsFrom(string s)
        {
            System.Text.RegularExpressions.RegexOptions ic = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            if (System.Text.RegularExpressions.Regex.IsMatch(s, @"\bfor no gain\b|\bno gain\b", ic)) return 0;
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(s, @"(?:for a loss of|loses|lost)\s+(\d+)\s+yards?", ic);
            if (m.Success) return -int.Parse(m.Groups[1].Value);
            m = System.Text.RegularExpressions.Regex.Match(s, @"\bfor (-?\d+) yards?", ic);
            if (m.Success) return int.Parse(m.Groups[1].Value);
            return int.MinValue;
        }
        // where a dead punt ended up: the last "at the XX 35" in the text (the first one is the punter's own snap)
        // v1.29.88: the yard line (1-49, counted from the goal line of the half the ball is in) where the ball is NOW, read from the game, for plays whose text does not say where it ended up; -1 if unknown
        int PaGameBallYardLine()
        {
            try
            {
                object mm = AnStatic("MatchManager", "instance"); if (mm == null) return -1;
                float ball = PfdF(XGet(mm, "ballOn")); Type ft = FindTypeAny("FieldManager");
                MethodInfo conv = ft == null ? null : ft.GetMethod("ConvertDistanceToYards", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                float yMid = -1f; try { if (conv != null) yMid = Math.Abs(PfdF(conv.Invoke(null, new object[] { Math.Abs(ball) }))); } catch { }
                if (yMid < 0f || yMid > 50.5f || (Math.Abs(ball) > 0.5f && yMid < 0.5f)) yMid = Math.Abs(ball) / 0.48f;
                int yl = 50 - (int)Math.Round(yMid); return yl >= 1 && yl <= 49 ? yl : -1;
            }
            catch { return -1; }
        }
        static int PaPuntSpot(string body) { int v; return int.TryParse(PaLast(body, @"at the [A-Z]{2,4} (\d+)"), out v) && v >= 1 && v <= 50 ? v : -1; }
        // who recovered the fumble: the last "NAME (POS) recovered the fumble" in the play text
        static string PaRecoverer(string body) { return PaLast(body, PaNameRx + @" \(\w+\) recovered the fumble").Trim(); }
        static string PaLast(string text, string rx)
        {
            System.Text.RegularExpressions.MatchCollection mc = System.Text.RegularExpressions.Regex.Matches(text, rx);
            if (mc.Count == 0) return ""; System.Text.RegularExpressions.Match m = mc[mc.Count - 1]; return m.Groups.Count > 1 ? m.Groups[1].Value : m.Value;
        }
        static string PaFirst(string s, string rx) { System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(s, rx); return m.Success ? m.Groups[1].Value.Trim() : ""; }

        // ownerHome: is the home team the one on offense (1) / defense (2) at the snap; 0 = unknown
        PaEv PaClassify(string text, out string skip)
        {
            skip = "";
            System.Text.RegularExpressions.RegexOptions ic = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            string desc = text ?? ""; int fi = desc.IndexOf("FLAG:"); string flag = fi >= 0 ? desc.Substring(fi) : ""; if (fi >= 0) desc = desc.Substring(0, fi);
            string[] segs = desc.Split('|'); string body = desc;
            if (segs.Length >= 4) body = string.Join("|", segs, 3, segs.Length - 3);
            else if (segs.Length == 3) { System.Text.RegularExpressions.Match fm = System.Text.RegularExpressions.Regex.Match(segs[2], @"^(.*?)\s{3,}(.*)$", System.Text.RegularExpressions.RegexOptions.Singleline); body = fm.Success ? fm.Groups[2].Value : ""; }
            if (flag.IndexOf("accepted", StringComparison.OrdinalIgnoreCase) >= 0 || paPenCap || MusPenOnPlay()) { skip = "penalty on the play (the referee covers it)"; return null; }
            if (System.Text.RegularExpressions.Regex.IsMatch(desc, @"\bkneel|\bspike\b", ic)) { skip = "kneel / spike"; return null; }
            int O = paOff; bool offHome = O == 1; PaEv e = new PaEv(); e.offHome = offHome; e.why = "";
            bool known = O != 0;
            string pre = segs.Length >= 3 ? segs[1] + " " + segs[2] : "";   // what was called before the snap (a "Next: extra point" at the end of a touchdown play must not count)
            int dl = 0; { int h1 = MusScore("homeScore_Txt"), a1 = MusScore("awayScore_Txt"); if (h1 >= 0 && a1 >= 0 && sfxHomeSnap >= 0 && sfxAwaySnap >= 0) dl = (h1 + a1) - (sfxHomeSnap + sfxAwaySnap); }
            // the play right after a touchdown is the extra point (a kick) or the two-point try; the text before the snap says so too when it can
            bool xp = System.Text.RegularExpressions.Regex.IsMatch(pre, @"extra point|\bPAT\b|point after", ic) || (paPrevTd && paFg), two = !xp && (System.Text.RegularExpressions.Regex.IsMatch(pre, @"two.?point|\b2.?pt\b|conversion", ic) || (paPrevTd && !paFg && !paSt));
            if (string.IsNullOrEmpty(text) && (paFg || paSt)) { skip = "kicking play and no play text yet (cannot tell an extra point from a field goal)"; return null; }
            bool miss = System.Text.RegularExpressions.Regex.IsMatch(body, @"no good|missed|wide|blocked|fails|failed|\bshort\b(?! of the)", ic);
            string d1 = PaFirst(body, @"(\d+)\s*[- ]?\s*yards?\s*(?:field goal|FG)"); if (d1.Length == 0) d1 = PaFirst(body, @"(?:field goal|FG)[^.]*?(\d+)\s*yards?");
            if (d1.Length > 0) int.TryParse(d1, out e.dist);
            string qb = PaFirst(body, PaNameRx + @" hauls it in");
            if (xp || two)
            {
                bool made = dl >= (xp ? 1 : 2) || paMadeFG || (two && paTd) || (dl == 0 && !miss && System.Text.RegularExpressions.Regex.IsMatch(body, @"\bgood\b|\bmade\b|converts|successful|\bscores\b", ic));
                e.kind = (xp ? "xp_" : "two_") + (made ? "good" : "no_good"); e.good = known && (made ? offHome : !offHome);
                return e;
            }
            if (paSafety || (dl == 2 && !xp && !two && !paFg)) { e.kind = "safety"; e.good = known && !offHome; return e; }
            if (paTd || (dl >= 6 && !paFg))
            {
                bool scoreHome = paSt && !paFg ? (O != 1) : (offHome != (paTurn && !paSt));
                e.kind = "td"; e.good = known && scoreHome; return e;
            }
            if (paFg)
            {
                bool fgMade = paMadeFG || dl >= 3;
                if (e.dist < 0) { string d2 = PaFirst(body, @"(\d{2})\s*[- ]?\s*(?:yards?|yds?)\b"); int dv; if (d2.Length > 0 && int.TryParse(d2, out dv) && dv >= 15 && dv <= 75) e.dist = dv; }
                if (e.dist < 0 && paYtg > 0) e.dist = paYtg + 17;
                bool blocked = !fgMade && System.Text.RegularExpressions.Regex.IsMatch(body, @"(?:kick|punt|attempt|goal|FG)\W+(?:is |was |gets |has been )?blocked|\bblocks? the (?:kick|punt|field goal|FG)|blocked (?:kick|punt|field goal)", ic);
                if (blocked) { e.kind = "blocked"; e.good = known && !offHome; }
                else if (fgMade) { e.kind = "fg_good"; e.good = known && offHome; e.kickerName = PaFirst(body, PaNameRx + @"['’]s \d+[- ]?yard"); if (e.kickerName.Length == 0) e.kickerName = PaFirst(body, @"[Ff]ield goal:\s*" + PaNameRx); e.kicker = PaNumOf(e.kickerName); }
                else { e.kind = "fg_no_good"; e.good = known && !offHome; }
                return e;
            }

            if (paSt)
            {
                e.offHome = O == 2;   // for returns: the returning team
                e.good = known && O == 2;
                if (System.Text.RegularExpressions.Regex.IsMatch(body, @"(?:kick|punt|attempt|goal|FG)\W+(?:is |was |gets |has been )?blocked|\bblocks? the (?:kick|punt|field goal|FG)|blocked (?:kick|punt|field goal)", ic)) { e.kind = "blocked"; return e; }
                if (System.Text.RegularExpressions.Regex.IsMatch(body, @"touchback", ic)) { e.kind = "touchback"; return e; }
                if (System.Text.RegularExpressions.Regex.IsMatch(pre, @"PUNT", System.Text.RegularExpressions.RegexOptions.None) && !System.Text.RegularExpressions.Regex.IsMatch(pre, @"KICKOFF") && !System.Text.RegularExpressions.Regex.IsMatch(body, @"hauls it in at the [A-Z]{2,4} -?\d+\.[^.]*punts\.\s*\S+ \S+[^.]*hauls it in|[Ff]air catch|[Tt]ackled", ic))
                {
                    // a punt nobody caught: out of bounds or downed (wording of the game's text is a guess - unmatched plays are still logged as "no call" with their text)
                    if (System.Text.RegularExpressions.Regex.IsMatch(body, @"out of bounds|out-of-bounds|goes out|steps out|sideline", ic)) { e.kind = "punt_oob"; e.yardline = PaPuntSpot(body); PaLog("punt: out of bounds at " + e.yardline); return e; }
                    if (System.Text.RegularExpressions.Regex.IsMatch(body, @"\bdowned\b|\bdowns\b|ball is down|downed by", ic)) { e.kind = "punt_downed"; e.yardline = PaPuntSpot(body); PaLog("punt: downed at " + e.yardline); return e; }
                    // the game's text for a downed punt says nothing about the punt (only the snap: "NAME hauls it in at the AUS 31. Next: 1st & 10."): nobody caught it, no tackle, no fair catch, no fumble - it was downed, at the ball spot the game now has
                    if (!System.Text.RegularExpressions.Regex.IsMatch(body, @"fumble|muff|recovered|penalty|flag", ic))
                    { int ylg = PaGameBallYardLine(); bool oobTap = paOobTicks > 0 && DateTime.UtcNow.Ticks - paOobTicks < 25L * 10000000L; if (oobTap) paOobTicks = 0; string bo = "?"; try { bo = PfdF(XGet(AnStatic("MatchManager", "instance"), "ballOn")).ToString("F2", CultureInfo.InvariantCulture); } catch { }
                      if (ylg >= 1 || oobTap) { e.kind = oobTap ? "punt_oob" : "punt_downed"; e.yardline = ylg; PaLog("punt: no result in the play text - treated as " + (oobTap ? "out of bounds (the commentary said PUNT_OOB)" : "downed") + " at " + ylg + " (the game's ball spot, ballOn " + bo + ")"); return e; } }
                }
                if (System.Text.RegularExpressions.Regex.IsMatch(body, @"\bfumble[ds]?\b", ic))      // the returner coughed it up: kept by his team = "fumble", lost = "fumble, defense"
                {
                    PaLog("special teams fumble: " + (System.Text.RegularExpressions.Regex.IsMatch(body, @"possession regained", ic) ? "kept by the returning team" : "lost to the kicking team"));
                    bool kept = System.Text.RegularExpressions.Regex.IsMatch(body, @"possession regained", ic), retHome = O == 2; e.recName = PaRecoverer(body);
                    e.offHome = retHome; e.kind = kept ? "fumble_off" : "fumble_def"; e.good = known && (kept ? retHome : !retHome); return e;
                }
                if (System.Text.RegularExpressions.Regex.IsMatch(pre, @"KICKOFF", System.Text.RegularExpressions.RegexOptions.None) && !System.Text.RegularExpressions.Regex.IsMatch(body, @"hauls it in|[Tt]ackled|returned|return", ic) || (System.Text.RegularExpressions.Regex.IsMatch(body, @"hauls it in at the [A-Z]{2,4} -\d", ic) && System.Text.RegularExpressions.Regex.IsMatch(pre, @"KICKOFF"))) { e.kind = "touchback"; return e; }
                if (PaLast(body, @"hauls it in at the [A-Z]{2,4} (-?\d+)").StartsWith("-")) { skip = "punt downed in the end zone"; return null; }
                string retPart = body; { int pk = body.LastIndexOf(" punts.", StringComparison.OrdinalIgnoreCase); if (pk >= 0) retPart = body.Substring(pk); }      // after the punt: the punter's own catch of the snap is not the returner's
                string t1 = PaFirst(retPart, @"hauls it in at the [A-Z]{2,4} (\d+)"), t1s = PaFirst(retPart, @"hauls it in at the ([A-Z]{2,4}) \d+");      // the first catch after the kick is where the return starts (a recovered fumble later in the text is not)
                string t2 = PaLast(body, @"[Tt]ackled[^.]*? at the [A-Z]{2,4} (\d+)"), t2s = PaLast(body, @"[Tt]ackled[^.]*? at the ([A-Z]{2,4}) \d+");
                if (System.Text.RegularExpressions.Regex.IsMatch(body, @"fair catch", ic))
                { e.kind = "faircatch"; int yl; if (t1.Length > 0 && int.TryParse(t1, out yl)) e.yardline = yl; int fr = PaNumOf(PaFirst(body, @"[Ff]air catch by " + PaNameRx)); if (fr >= 0) paRetNum[(O == 2 ? 1 : 2) + 2] = fr; return e; }
                { int hi = body.LastIndexOf("hauls it in", StringComparison.OrdinalIgnoreCase);
                  if (hi >= 0 && System.Text.RegularExpressions.Regex.IsMatch(body, @"\bpunts\b", ic) && !System.Text.RegularExpressions.Regex.IsMatch(body.Substring(hi), @"[Tt]ackled|breaks a tackle", ic) && t1.Length > 0)
                  { e.kind = "faircatch"; int yl2; if (int.TryParse(t1, out yl2)) e.yardline = yl2; return e; } }      // a punt caught and not brought down: called like a fair catch at the catch spot
                int a, b;
                if (t1.Length > 0 && t2.Length > 0 && int.TryParse(t1, out a) && int.TryParse(t2, out b))
                {
                    e.kind = "return"; bool retMid = !(t1s == t2s && b - a > -6); e.yards = !retMid ? b - a : (50 - a) + (50 - b);
                    if (retMid || e.yards >= 20 || e.yards < 0) PaLog("return yards: caught at " + t1s + " " + t1 + ", tackled at " + t2s + " " + t2 + " -> " + e.yards + " yds (" + (retMid ? "midfield rule" : "same side") + "; home " + sbHomeAbbr + ", away " + sbAwayAbbr + ", kicking side " + O + ")");     // the same team code on both spots with a big drop means the ball crossed midfield: the code on the second spot is not reliable
                    e.returner = PaNumOf(PaLast(body, PaNameRx + @" hauls it in at the [A-Z]{2,4} \d+")); if (e.returner >= 0) paRetNum[(O == 2 ? 1 : 2) + (System.Text.RegularExpressions.Regex.IsMatch(pre, "KICKOFF") ? 0 : 2)] = e.returner;
                    e.good = known && ((O == 2 && e.yards >= paHypeMin) || (O == 1 && e.yards < 0));
                    return e;
                }
                skip = "special teams play with nothing to announce afterwards (" + (body.Length > 60 ? body.Substring(0, 60) : body) + ")"; return null;
            }
            if (known && !paTurn && paDd.Length > 0 && paDd[0] == '4' && SfxBall() != 0 && SfxBall() != O) { e.kind = "tod"; e.good = !offHome; return e; }
            e.passer = PaNumOf(qb);
            bool paFum = System.Text.RegularExpressions.Regex.IsMatch(body, @"fumble", ic);
            if (System.Text.RegularExpressions.Regex.IsMatch(body, @"intercepted", ic) || (paTurn && paPass && !paInc && !paSack && !paFum))
            {
                e.kind = "int"; e.good = known && !offHome;
                e.defName = PaFirst(body, PaNameRx + @" \(\w+\) intercepted"); if (e.defName.Length == 0) e.defName = PaFirst(body, @"intercepted (?:by|at)\s+" + PaNameRx); if (e.defName.Length == 0) e.defName = PaFirst(body, @"[Ii]nterception:?\s*" + PaNameRx);
                e.defender = PaNumOf(e.defName);
                return e;
            }
            if (paFum || (paTurn && (!paPass || paSack)))
            {
                bool defRec = paTurn; e.recName = PaRecoverer(body); e.kind = defRec ? "fumble_def" : "fumble_off"; e.good = known && (defRec ? !offHome : offHome); return e;
            }
            if (System.Text.RegularExpressions.Regex.IsMatch(body, @"\bsack", ic) || (paSack && !System.Text.RegularExpressions.Regex.IsMatch(body, @"rolls|scrambl|runs for|keeps it|\bdraw\b|sneak", ic)))
            {
                e.stopName = PaFirst(body, @"Sack:\s*" + PaNameRx); e.kind = "sack"; int y = PaYardsFrom(body); if (y == int.MinValue) { y = PaYardsFromDd(segs, body); if (y != int.MinValue) y = -Math.Abs(y); } if (y != int.MinValue) e.yards = Math.Abs(y); e.good = known && !offHome; return e;
            }
            if (paInc && !System.Text.RegularExpressions.Regex.IsMatch(body, @"makes the catch for \d+ yards?", ic))     // "did not get his feet down - incomplete" followed by a catch for yards is the game ruling it complete
            {
                e.kind = "incomplete"; e.good = known && !offHome;
                string tg = PaFirst(body, @"intended for #(\d+)"), df = PaFirst(body, @"in coverage: #(\d+)");
                int v; if (tg.Length > 0 && int.TryParse(tg, out v)) e.target = v; if (df.Length > 0 && int.TryParse(df, out v)) e.defender = v;
                return e;
            }
            bool caught = System.Text.RegularExpressions.Regex.IsMatch(body, @"makes the catch|catches", ic) || (paPass && !System.Text.RegularExpressions.Regex.IsMatch(body, @"\b(runs|rushes|scrambles)\b", ic));
            e.first = System.Text.RegularExpressions.Regex.IsMatch(body, @"first down", ic);
            e.yards = PaYardsFrom(body); if (e.yards == int.MinValue) e.yards = PaYardsFromDd(segs, body);
            if (caught)
            {
                e.kind = "pass";
                int cv = PaNumOf(PaFirst(body, PaNameRx + @" makes the catch")); string rc = PaFirst(body, @"intended for #(\d+)"); int rv; if (cv >= 0) e.receiver = cv; else if (rc.Length > 0 && int.TryParse(rc, out rv)) e.receiver = rv; else e.receiver = -1;   // the player who caught it, not the one the pass was aimed at (tipped balls)
            }
            else { e.kind = "rush"; e.stopName = PaFirst(body, @"(?:Solo tackle|Tackled by|Tackle):?\s*" + PaNameRx); string cn = PaFirst(body, PaNameRx + @" (?:runs|rushes|scrambles|loses|gains|takes it|keeps it)\b"); if (cn.Length == 0) cn = PaLast(body, PaNameRx + @" hauls it in"); e.carrier = PaNumOf(cn); }
            e.good = known && offHome;
            if (e.yards == int.MinValue) { skip = e.kind + ": no yardage found in the play text"; return null; }
            return e;
        }

        void PaFire(string text, bool fallback)
        {
            paPend = false;
            if (!string.IsNullOrEmpty(text)) paLastKey = PaTextKey(text);
            string skip; PaEv e = PaClassify(text, out skip); if (e != null && (e.kind == "two_good" || e.kind == "two_no_good")) tdTwoAt = Time.realtimeSinceStartup; paPrevTd = e != null && e.kind == "td"; if (e != null && (e.kind == "xp_good" || e.kind == "xp_no_good" || e.kind == "two_good" || e.kind == "two_no_good" || e.kind == "fg_good" || e.kind == "safety")) paExpectKick = true;
            string shown = (text ?? "").Replace("\n", " "); if (shown.Length > 520) shown = shown.Substring(0, 520) + "...";
            paPenSkipTd = e == null && paTd && skip.StartsWith("penalty");
            if (e == null) { PaLog("no call" + (skip.Length > 0 ? ": " + skip : "") + (fallback ? " [no play text yet]" : "") + " | " + shown); return; }
            e.why = (fallback ? "from flags only; " : "") + (paOff == 1 ? "home offense" : paOff == 2 ? "away offense" : "offense unknown") + (e.yards != int.MinValue ? "; " + e.yards + " yds" : "") + (e.carrier >= 0 ? "; carrier #" + e.carrier : "") + (e.passer >= 0 ? "; passer #" + e.passer : "") + (e.receiver >= 0 ? "; receiver #" + e.receiver : "") + (e.good ? "; HYPE side" : "");
            if (paHurry && (e.kind == "rush" || e.kind == "pass" || e.kind == "incomplete" || e.kind == "sack" || e.kind == "int")) { e.hurry = paHurryNow; if (e.hurry) e.why += "; HURRY-UP"; }
            paLastHurry = paHurryNow; paHurryNow = false;
            try { MicdFromEvent(e); } catch { }
            try
            {
                float bigY = sfxAwayBigYards >= 0f ? sfxAwayBigYards : paBigPlay;
                // the away-team groan / cheer for a big catch happens ONLY at the instant of a deep catch (Catch_Post, air yards); the gain after the play (air + run after the catch) never triggers it
                if (e.kind == "pass" && !e.offHome && paOff == 2 && sfxAwayBig != "off" && !catchFiredThisPlay && e.yards != int.MinValue && e.yards >= bigY)
                    SfxLog("away big catch: the play gained " + e.yards + " yds in total, but the catch itself was only " + catchAir.ToString("F1", CultureInfo.InvariantCulture) + " yd through the air - no crowd reaction (it is only for a deep catch, at the catch)");
            }
            catch { }
            RefCall c = PaCompose(e);
            if (c == null) { PaLog("nothing to say for " + e.kind + " (" + e.why + ") - clips missing? | " + shown); return; }
            PaLog(e.kind + " -> " + e.why + " | " + shown);
            RefEnqueue(c);
        }

        // a penalty on a touchdown play was DECLINED: the touchdown stands - say it, and expect the extra point (otherwise the PAT gets a "1st and goal" setup call)
        bool paPenSkipTd;
        void PaDeclinedTd()
        {
            if (!paPenSkipTd) return; paPenSkipTd = false;
            bool offHome = paOff == 1; bool scoreHome = paSt && !paFg ? (paOff != 1) : (offHome != (paTurn && !paSt));
            PaEv e = new PaEv(); e.kind = "td"; e.offHome = offHome; e.good = paOff != 0 && scoreHome; e.why = "penalty declined - the touchdown stands";
            paPrevTd = true;
            RefCall c = PaCompose(e); if (c != null) { PaLog("td -> " + e.why); RefEnqueue(c); }
        }

        // pa_test rush 12 home c28   |   pa_test pass 25 home p12 r88 first   |   pa_test td home   |   pa_test fg home miss   (kinds: rush pass sack incomplete int fumble td safety tod blocked fg xp two touchback faircatch return)
        void PaTest(string arg)
        {
            string[] w = arg.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries); if (w.Length == 0) return;
            if (w[0].ToLowerInvariant() == "setup")
            {
                // pa_test setup 2 13 own 32   |   pa_test setup 4 goal opp 3   |   pa_test setup 1 10 mid
                int dn = 1, ds = 10, sy = 0, sp = 0; bool gl = false, gotD = false;
                for (int i = 1; i < w.Length; i++) { string t = w[i].ToLowerInvariant(); int v; if (t == "goal") gl = true; else if (t == "own") sp = 1; else if (t == "opp") sp = 2; else if (t == "mid") sp = 3; else if (int.TryParse(t, out v)) { if (i == 1) dn = v; else if (!gotD && !gl) { ds = v; gotD = true; } else sy = v; } }
                RefCall sc = PaComposeSetup(dn, ds, gl, sp, sy);
                if (sc == null) { PaLog("test: nothing to say for '" + arg + "' (clips missing?)"); return; }
                PaLog("test: " + arg + " -> " + string.Join(" + ", sc.clips.ToArray())); RefEnqueue(sc); return;
            }
            PaEv e = new PaEv(); string k = w[0].ToLowerInvariant(); bool home = false, miss = false, turn = false; int num = int.MinValue;
            for (int i = 1; i < w.Length; i++)
            {
                string t = w[i].ToLowerInvariant(); int v;
                if (t == "home") home = true; else if (t == "away") home = false; else if (t == "miss") miss = true; else if (t == "turn") turn = true; else if (t == "first") e.first = true;
                else if (int.TryParse(t, out v)) num = v;
                else if (t.Length > 1 && int.TryParse(t.Substring(1), out v))
                {
                    switch (t[0]) { case 'c': e.carrier = v; break; case 'p': e.passer = v; break; case 'r': e.receiver = v; break; case 'd': e.defender = v; break; case 't': e.target = v; break; case 'k': e.kicker = v; break; case 'u': e.returner = v; break; }
                }
            }
            e.offHome = home; e.yards = num; e.dist = num >= 0 ? num : -1; e.yardline = num;
            switch (k)
            {
                case "rush": case "pass": case "sack": case "incomplete": e.kind = k; e.good = home; if (k == "sack" || k == "incomplete") e.good = !home; break;
                case "int": e.kind = "int"; e.good = !home; break;
                case "fumble": e.kind = turn ? "fumble_def" : "fumble_off"; e.good = turn ? !home : home; break;
                case "td": e.kind = "td"; e.good = home; break;
                case "safety": e.kind = "safety"; e.good = home; break;
                case "tod": e.kind = "tod"; e.good = !home; break;
                case "blocked": e.kind = "blocked"; e.good = home; break;
                case "fg": e.kind = miss ? "fg_no_good" : "fg_good"; e.good = miss ? !home : home; break;
                case "xp": e.kind = miss ? "xp_no_good" : "xp_good"; e.good = miss ? !home : home; break;
                case "two": e.kind = miss ? "two_no_good" : "two_good"; e.good = miss ? !home : home; break;
                case "touchback": e.kind = "touchback"; e.good = home; break;
                case "faircatch": e.kind = "faircatch"; e.good = home; break;
                case "return": e.kind = "return"; e.good = home; break;
                default: PaLog("test: unknown kind '" + k + "'"); return;
            }
            e.why = "test";
            RefCall c = PaCompose(e);
            if (c == null) { PaLog("test: nothing to say for '" + arg + "' (a needed clip is missing, or the yardage was left out)"); return; }
            PaLog("test: " + arg + " -> " + string.Join(" + ", c.clips.ToArray())); RefEnqueue(c);
        }

        class PaPl { public string name = "", pos = ""; public int num = -1, side; }
        string paLastSetupKey = ""; float paLastSetupAt; static int[] paRetNum = new int[] { -1, -1, -1, -1, -1, -1 }; int paRosterTries; bool paSetupDefer; float paDeferEval; static readonly List<PaPl> paPlayers = new List<PaPl>();
        bool paSawSnap; /* false from the start of a match until its first snap: the game's static play flags can still hold the PREVIOUS game's values then, which looked like a play ending and made the opening kickoff of every later game get a setup call */
        bool paExpectKick = true, paHalfKick; int paPlaysSeen; string paQtrSeen = "";
        static int PaPlayerNum(int side, string pos)
        {
            string longName = pos == "K" ? "Kick" : pos == "P" ? "Punt" : pos;
            foreach (PaPl p in paPlayers) if (p.side == side && p.num >= 0 && (string.Equals(p.pos, pos, StringComparison.OrdinalIgnoreCase) || p.pos.StartsWith(longName, StringComparison.OrdinalIgnoreCase))) return p.num;
            return -1;
        }

        static string PaPlayerName(int side, int num)
        {
            if (num < 0) return "";
            foreach (PaPl p in paPlayers) if (p.side == side && p.num == num) return p.name;
            return "";
        }
        // the play is about to be announced by the game: say down, distance and ball spot (not before a kickoff or an extra point)
        void PaSetupFromGame(bool force = false)
        {
            if (paPlaysSeen == 0 && !paExpectKick) { paExpectKick = true; }
            if (paExpectKick || paPrevTd) { PaLog("setup: skipped (" + (paExpectKick ? "kickoff" : "extra point / two-point try") + " next)"); return; }
            if (!paSawSnap) { PaLog("setup: skipped (no snap yet in this match - the opening kickoff comes first)"); return; }
            {   // a touchdown that stands (the score moved by 6 or more since the last snap) is always followed by the extra point / two-point try - whatever happened with a penalty flag on the play
                int hS = MusScore("homeScore_Txt"), aS = MusScore("awayScore_Txt");
                if (hS >= 0 && aS >= 0 && sfxHomeSnap >= 0 && sfxAwaySnap >= 0 && (hS + aS) - (sfxHomeSnap + sfxAwaySnap) >= 6) { paPrevTd = true; PaLog("setup: skipped (the last play scored a touchdown - the extra point / two-point try is next)"); return; }
            }
            if (paHurry && !paHurrySetup)
            {
                bool hu = paLastHurry; try { object pm = AnStatic("PlayManager", "instance"); object hv = pm == null ? null : XGet(pm, "isOffenseInHurryUpMode"); if (hv is bool && (bool)hv) hu = true; } catch { }
                if (hu) { PaLog("setup: skipped (hurry-up offense)"); return; }
            }
            object mm = AnStatic("MatchManager", "instance"); if (mm == null) return;
            float ball = PfdF(XGet(mm, "ballOn")), fd = PfdF(XGet(mm, "firstDown"));
            int down = 0; int.TryParse(Convert.ToString(XGet(mm, "Down"), CultureInfo.InvariantCulture), out down);
            string dd = SfxDd(); bool goal = dd.IndexOf("goal", StringComparison.OrdinalIgnoreCase) >= 0 || System.Text.RegularExpressions.Regex.IsMatch(dd, @"&\s*GL\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase); bool inches = System.Text.RegularExpressions.Regex.IsMatch(dd, @"&\s*IN\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (down == 4 && !force) { paSetupDefer = true; paDeferEval = 0f; PaLog("setup: 4th down - waiting to see whether it is a punt"); return; }
            Type ft = FindTypeAny("FieldManager"); int dist = -1; float yMid = -1f;
            MethodInfo fdiff = ft == null ? null : ft.GetMethod("FindDifference", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo conv = ft == null ? null : ft.GetMethod("ConvertDistanceToYards", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            try { if (fdiff != null && conv != null) dist = (int)Math.Round(PfdF(conv.Invoke(null, new object[] { fdiff.Invoke(null, new object[] { fd, ball }) }))); } catch { }
            try { if (conv != null) yMid = Math.Abs(PfdF(conv.Invoke(null, new object[] { Math.Abs(ball) }))); } catch { }
            if (yMid < 0f || yMid > 50.5f || (Math.Abs(ball) > 0.5f && yMid < 0.5f)) yMid = Math.Abs(ball) / 0.48f;
            System.Text.RegularExpressions.Match dm = System.Text.RegularExpressions.Regex.Match(dd, @"(\d)\s*(?:st|nd|rd|th)?\s*&\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (dm.Success) { if (down < 1 || down > 4) down = int.Parse(dm.Groups[1].Value); if (dist < 1 || dist > 99) dist = int.Parse(dm.Groups[2].Value); }
            if (inches) dist = 1;
            string ddk = down + "/" + dist + "/" + ball.ToString("F2", CultureInfo.InvariantCulture);
            if (ddk == paLastSetupKey && Time.realtimeSinceStartup - paLastSetupAt < 12f) { PaLog("setup: skipped (already said)"); return; }
            if (down == 1 && dist > 25) { PaLog("setup: skipped (kickoff spot)"); return; }
            paLastSetupKey = ddk; paLastSetupAt = Time.realtimeSinceStartup;
            int yl = 50 - (int)Math.Round(yMid), spot = 0;
            bool north = MusFlag("OffenseGoingNorth");
            if (yl >= 50 || Math.Abs(ball) < 0.25f) { spot = 3; yl = 50; }
            else spot = ((north && ball < 0f) || (!north && ball > 0f)) ? 1 : 2;       // own half = the half the offense starts from (checked against the log)
            paYtg = spot == 3 ? 50 : spot == 1 ? 100 - yl : yl;
            PaLog("setup: down " + down + ", distance " + dist + (goal ? " (goal)" : "") + ", ballOn " + ball.ToString("F2", CultureInfo.InvariantCulture) + ", north " + north + ", board '" + dd + "', spot text '" + (sbSc == null ? "" : SbTxtOf(XGet(sbSc, "yardline_Txt") as Component).Trim()) + "' -> " + (spot == 1 ? "own " + yl : spot == 2 ? "opponent " + yl : "midfield") + ", ball " + (SfxBall() == 1 ? "home" : SfxBall() == 2 ? "away" : "?"));
            if (down < 1 || (!goal && dist < 1)) { PaLog("setup: can't read down and distance"); return; }
            RefCall c = PaComposeSetup(down, dist, goal, spot, yl);
            if (c == null) { PaLog("setup: nothing to say (clips missing?)"); return; }
            PaCutPrevious("play setup"); RefEnqueue(c);
        }

        // the offense broke the huddle for the next play: stop announcing the previous one (what is playing is cut, what is queued from the previous play is dropped)
        void PaCutPrevious(string why)
        {
            if (!paCutOld) return;
            try
            {
                int dropped = 0; bool cur = false;
                if (refCur != null && refCur.why.StartsWith("PA ") && !refCur.why.StartsWith("PA setup") && !refCur.why.Contains("formation")) { refCur = null; cur = true; refNext = Time.realtimeSinceStartup; }
                if (refCalls.Count > 0)
                {
                    RefCall[] all = refCalls.ToArray(); refCalls.Clear();
                    foreach (RefCall rc in all) { if (rc.why.StartsWith("PA ") && !rc.why.StartsWith("PA setup") && !rc.why.Contains("formation")) dropped++; else refCalls.Enqueue(rc); }
                }
                if (cur && refSrc != null) { MethodInfo st = refTAS.GetMethod("Stop", Type.EmptyTypes); if (st != null) st.Invoke(refSrc, null); }
                if (cur || dropped > 0) PaLog("cut the previous play's call (" + why + "): " + (cur ? "stopped the one playing" : "") + (dropped > 0 ? (cur ? ", " : "") + dropped + " queued dropped" : ""));
            }
            catch (Exception ex) { PaLog("cut failed: " + ex.Message); }
        }
        // the next play has been chosen: "[#] lining up for the kickoff." / "[#] in punt formation."
        void PaChosenPoll(float now, bool act)
        {
            if (paPend) { paChosenUntil = now + 4f; return; }
            if (paSetupDefer && paDeferEval > 0f && now >= paDeferEval)
            {
                paSetupDefer = false;
                bool pu0 = MusFlag("IsPunt") || (MusFlag("IsSpecialTeamsPlay") && !MusFlag("IsKickoff") && !MusFlag("IsFG") && !MusFlag("IsRunningPAT"));
                if (pu0) PaLog("setup: skipped (punt)"); else PaSetupFromGame(true);
            }
            bool ko = MusFlag("IsKickoff"), fg = MusFlag("IsFG"), pat = MusFlag("IsRunningPAT"), st = MusFlag("IsSpecialTeamsPlay"), pu = MusFlag("IsPunt");
            string dd = SfxDd(); bool fourth = dd.Length > 0 && dd[0] == '4';
            if (!paChosenLogged && (ko || fg || pat || st || pu || paExpectKick)) { paChosenLogged = true; PaLog("formation check: kickoff " + ko + ", punt " + pu + ", special teams " + st + ", FG " + fg + ", PAT " + pat + ", expecting kickoff " + paExpectKick + ", board '" + dd + "'"); }
            if (pat) paExpectKick = true;
            if (fg || pat) { paChosenDone = true; return; }
            bool kick = ko || ((paExpectKick || paHalfKick) && (st || pu)), punt = !kick && (pu || (fourth && st && !ko));
            if (!kick && !punt) return;
            paChosenDone = true; if (kick) paHalfKick = false; int side = SfxBall(); RefCall c = new RefCall { why = "PA " + (kick ? "kickoff" : "punt") + " formation" };
            int num = side == 0 ? -1 : PaPlayerNum(side, kick ? "K" : "P");
            if (!PaSegWho(c.clips, kick ? "pa_kickoff_lining" : "pa_punt_formation", PaPlayerName(side, num), num, false, true)) PaSeg(c.clips, kick ? "pa_kickoff_lining" : "pa_punt_formation", false);
            int rcv = side == 0 ? 0 : (side == 1 ? 2 : 1); int rnum = -1; if (rcv != 0) { try { rnum = PaDepthReturner(rcv, !kick); } catch { } if (rnum < 0) rnum = paRetNum[rcv + (kick ? 0 : 2)]; }
            if (rnum >= 0 && RefHave("pa_to_receive")) { if (!PaSegWho(c.clips, "pa_to_receive", PaPlayerName(rcv, rnum), rnum, false, true)) PaSeg(c.clips, "pa_to_receive", false); }
            if (c.clips.Count > 0) PaCutPrevious("formation");
            if (c.clips.Count > 0) { PaLog((kick ? "kickoff" : "punt") + " formation call" + (num >= 0 ? " (#" + num + ")" : " (no number known)")); RefEnqueue(c); }
        }

        static bool paDepthSigLogged; static object[] paTeams = new object[3]; static bool[] paDepthLogged = new bool[3];
        static string PaShort(object v)
        {
            if (v == null) return "null"; if (v is string || v.GetType().IsPrimitive || v.GetType().IsEnum) return v.ToString();
            System.Collections.IEnumerable en = v as System.Collections.IEnumerable; if (en == null) return v.GetType().Name;
            StringBuilder b = new StringBuilder("["); int k = 0; foreach (object x in en) { if (k++ >= 6) { b.Append("..."); break; } b.Append(x == null ? "null" : (x.GetType().IsPrimitive || x is string ? x.ToString() : x.GetType().Name)).Append(","); } return b.Append("]").ToString();
        }
        // the team's own kick / punt returner from its depth chart (re-read each time, so an injury swap shows up)
        int PaDepthReturner(int side, bool punt)
        {
            object team = side >= 1 && side <= 2 ? paTeams[side] : null; if (team == null) return -1;
            object chart = null; try { chart = team.GetType().GetProperty("TeamDepthChart").GetValue(team, null); } catch { }
            if (chart == null) return -1;
            if (!paDepthLogged[side])
            {
                paDepthLogged[side] = true; StringBuilder sb = new StringBuilder();
                foreach (MemberInfo mi in chart.GetType().GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                { object v = null; try { if (mi is FieldInfo) v = ((FieldInfo)mi).GetValue(chart); else if (mi is PropertyInfo && ((PropertyInfo)mi).GetIndexParameters().Length == 0 && ((PropertyInfo)mi).CanRead) v = ((PropertyInfo)mi).GetValue(chart, null); else if (mi is MethodInfo && mi.Name.IndexOf("return", StringComparison.OrdinalIgnoreCase) >= 0) { sb.Append("method " + mi.Name + "; "); continue; } else continue; } catch { continue; } sb.Append(mi.Name + "=" + PaShort(v) + "; "); }
                Logger.LogInfo("SCOREBUG pa: depth chart (side " + side + "): " + sb);
            }
            // the depth chart's own accessors: GetStartingKickReturner / GetStartingPuntReturner (a player) and ...Index (a roster index)
            foreach (string mn in new[] { punt ? "GetStartingPuntReturner" : "GetStartingKickReturner", punt ? "GetStartingPuntReturnerIndex" : "GetStartingKickReturnerIndex" })
            {
                MethodInfo m = null; foreach (MethodInfo mm in chart.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)) if (mm.Name == mn) { m = mm; break; }
                if (m == null) continue;
                try
                {
                    ParameterInfo[] ps = m.GetParameters(); object[] args = new object[ps.Length]; bool ok = true;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        string pt = ps[i].ParameterType.Name;
                        if (pt.StartsWith("RosterData")) args[i] = XGet(team, "MainRoster");
                        else if (pt.StartsWith("TeamData")) args[i] = team;
                        else if (ps[i].HasDefaultValue) args[i] = ps[i].DefaultValue;
                        else if (ps[i].ParameterType.IsValueType) args[i] = Activator.CreateInstance(ps[i].ParameterType);
                        else { ok = false; break; }
                    }
                    if (!ok) { if (!paDepthSigLogged) PaLog("depth chart: " + mn + " needs " + ps.Length + " argument(s) I can't fill"); continue; }
                    object r = m.Invoke(chart, args);
                    if (!paDepthSigLogged) PaLog("depth chart: " + mn + "(" + string.Join(", ", Array.ConvertAll(ps, p => p.ParameterType.Name + " " + p.Name)) + ") -> " + (r == null ? "null" : r.GetType().Name + " " + PaShort(r)));
                    if (r is int) { MethodInfo gp = team.GetType().GetMethod("GetPlayer"); object pl = gp.Invoke(team, new object[] { (int)r }); object nn = pl == null ? null : pl.GetType().GetProperty("Number").GetValue(pl, null); if (nn is int) { paDepthSigLogged = true; return (int)nn; } }
                    else if (r != null && r.GetType().Name.StartsWith("PlayerData")) { object nn = r.GetType().GetProperty("Number").GetValue(r, null); if (nn is int) { paDepthSigLogged = true; return (int)nn; } }
                }
                catch (Exception ex) { if (!paDepthSigLogged) PaLog("depth chart: " + mn + " failed: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); }
            }
            paDepthSigLogged = true;
            foreach (MemberInfo mi in chart.GetType().GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                string nm = mi.Name.ToLowerInvariant(); if (nm.Contains("k__backingfield") || !nm.Contains("return")) continue;
                bool isPunt = nm.Contains("punt"), isKick = nm.Contains("kick") || (!isPunt && !nm.Contains("pr") ); if (punt ? !isPunt : (isPunt || !isKick && !nm.Contains("kr"))) continue;
                object v = null; try { if (mi is FieldInfo) v = ((FieldInfo)mi).GetValue(chart); else if (mi is PropertyInfo && ((PropertyInfo)mi).GetIndexParameters().Length == 0) v = ((PropertyInfo)mi).GetValue(chart, null); else continue; } catch { continue; }
                if (v == null) continue;
                object first = v;
                if (!(v is string) && v is System.Collections.IEnumerable) { first = null; foreach (object x in (System.Collections.IEnumerable)v) { first = x; break; } }
                if (first == null) continue;
                if (first.GetType().Name.StartsWith("PlayerData")) { object nn = null; try { nn = first.GetType().GetProperty("Number").GetValue(first, null); } catch { } if (nn is int) return (int)nn; continue; }
                if (first is int)
                {
                    try { MethodInfo gp = team.GetType().GetMethod("GetPlayer"); object pl = gp.Invoke(team, new object[] { (int)first }); object nn = pl == null ? null : pl.GetType().GetProperty("Number").GetValue(pl, null); if (nn is int) return (int)nn; } catch { }
                }
            }
            return -1;
        }

        // ================================================================ CELEBRATIONS ================================================================
        // The game's players carry a CelebrationManager (PlayerAI.celebrations). SetCelebrationFromCategory(category, event) starts one of its own celebration animations.
        // celeb 1 = trigger them from the play result: touchdown (scorers celebrate, the other team is frustrated), turnovers (defense celebrates, offense frustrated)
        // celeb_teams home|away|both = whose players celebrate. celeb_test <Category> [offense|defense|all|#number] [event text] = try one right now.
        static float celebForcedAt; static readonly List<object> celebForcedList = new List<object>(); static readonly System.Random celebRng = new System.Random(); static float celebHold = 4.5f; static bool celebClipsLogged, celebForce = true, celebForced; static int celebForceLogged; static bool celebTouched; static string celebTeamCat = "Generic", celebTeamEv = ""; static float celebStateAt, celebState2At; static bool celebOn = false, celebLog = true; static string celebTeams = "home", celebTestPending = "";
        static readonly List<KeyValuePair<object, bool>> celebSnap = new List<KeyValuePair<object, bool>>(); static int celebLogged;
        static List<object> celebPlayersCache; static float celebPlayersAt = -10f;
        List<object> CelebPlayers(bool fresh = false)
        {
            float tn = Time.realtimeSinceStartup; if (!fresh && celebPlayersCache != null && tn - celebPlayersAt < 0.5f) return celebPlayersCache;
            List<object> l = new List<object>(); celebPlayersCache = l; celebPlayersAt = tn; Type pt = FindTypeAny("PlayerAI"); if (pt == null) return l;
            foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(pt)) { Component c = o as Component; if (c != null && c.gameObject.scene.IsValid() && c.gameObject.activeInHierarchy) l.Add(o); }
            return l;
        }
        static string CelebEventDefault(string cat) { switch (cat) { case "Touchdown": return "TOUCHDOWN"; case "FirstDownCelebration": return "FIRST DOWN"; case "QBCelebration": return "BIG THROW"; case "Generic": return "BIG RECEPTION"; case "DefensiveCelebration": return "BIG PLAY"; case "Frustrated": return "FRUSTRATED"; case "UpsetWithCall": return "UPSET"; default: return cat.ToUpperInvariant(); } }
        string CelebCatOf(object p) { object cm = XGet(p, "celebrations"); object c = cm == null ? null : XCall(cm, "GetCelebrationCategory"); return c == null ? "None" : c.ToString(); }
        // the game leaves a celebration on a player until something clears it: clear every celebration at the next snap (only after this mod has set some)
        void CelebReset() { celebTurnAt = 0f; if (!celebTouched) return; celebTouched = false; foreach (object p in CelebPlayers()) { try { if (CelebCatOf(p) != "None") XCall(p, "ResetCelebration"); if (celebForced) { object an = XGet(p, "anim"); if (an != null) XCall(an, "SetTrigger", "ForceIdle"); } } catch { } } celebForced = false; }
        void CelebSnapshot() { try { CelebGatherStop(); CelebRelease(); } catch { } CelebReset(); celebSnap.Clear(); foreach (object p in CelebPlayers(true)) { object v = XGet(p, "onOffense"); celebSnap.Add(new KeyValuePair<object, bool>(p, v is bool && (bool)v)); } }
        bool CelebSet(object p, string cat, string ev)
        {
            Type ct = FindTypeAny("CelebrationCategory"); if (ct == null) return false;
            object c = Enum.Parse(ct, cat); MethodInfo m = p.GetType().GetMethod("SetCelebrationFromCategory", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (m == null) return false; m.Invoke(p, new object[] { c, ev });
            if (celebForce) { try { CelebForceClip(p, cat); } catch (Exception ex) { PaLog("celeb force failed: " + ex.Message); } }
            return true;
        }
        // play the celebration clip directly (the animator only reads CelebrationType from certain states)
        void CelebForceClip(object p, string cat)
        {
            object cm = XGet(p, "celebrations"); object vo = cm == null ? null : XGet(cm, "celebrationValue"); if (vo == null) return;
            int v = Convert.ToInt32(vo); int n = v % 100; if (n <= 0) return;
            string pre = cat == "Generic" ? "Generic Celebration " : cat == "Touchdown" ? "TD Celebration " : cat == "FirstDownCelebration" ? "First Down Celebration " : cat == "QBCelebration" ? "QB Celebration " : cat == "DefensiveCelebration" ? "Defensive Celebration " : cat == "Frustrated" ? "Frustrated " : cat == "UpsetWithCall" ? "Upset With Call " : null;
            if (pre == null) return; string st = pre + n.ToString("00");
            object anim = XGet(p, "anim"); if (anim == null) return; Type at = anim.GetType();
            MethodInfo hs = at.GetMethod("HasState", new[] { typeof(int), typeof(int) }), cf = at.GetMethod("CrossFadeInFixedTime", new[] { typeof(string), typeof(float), typeof(int) });
            int hash = Animator_Hash(at, st); int layers = Convert.ToInt32(XGet(anim, "layerCount")); int used = -1;
            for (int l = 0; l < layers; l++) { if (hs != null && (bool)hs.Invoke(anim, new object[] { l, hash })) { used = l; break; } }
            if (used < 0)
            {
                // the game's values run past the clips that exist (e.g. 618 vs 13 Generic clips): pick a random clip that does exist
                List<string> have = new List<string>(); int hl = -1;
                for (int k = 1; k <= 30; k++) { string nm = pre + k.ToString("00"); int hh = Animator_Hash(at, nm); for (int l = 0; l < layers; l++) if (hs != null && (bool)hs.Invoke(anim, new object[] { l, hh })) { have.Add(nm); hl = l; break; } }
                if (have.Count == 0) { if (celebForceLogged++ < 5) PaLog("celeb force: no '" + pre + "NN' states on any layer"); return; }
                st = have[celebRng.Next(have.Count)]; used = hl;
            }
            cf.Invoke(anim, new object[] { st, 0.15f, used }); celebForced = true; celebForcedAt = Time.realtimeSinceStartup; if (!celebForcedList.Contains(p)) celebForcedList.Add(p);
            if (celebForceLogged++ < 5) PaLog("celeb force: " + CelebName(p) + " -> state '" + st + "' (layer " + used + ")");
        }
        int Animator_Hash(Type at, string st) { MethodInfo h = at.GetMethod("StringToHash", new[] { typeof(string) }); return h == null ? 0 : (int)h.Invoke(null, new object[] { st }); }
        // let go of players we forced into a clip: back to idle and clear the celebration, so the next play can start
        void CelebRelease()
        {
            foreach (object p in celebForcedList)
            {
                if (celebPerPlayer && InGatherActive(p)) continue;
                try
                {
                    XCall(p, "ResetCelebration"); object an = XGet(p, "anim"); if (an == null) continue; Type at = an.GetType();
                    try { MethodInfo gf = at.GetMethod("GetFloat", new[] { typeof(string) }); if (gf != null && (float)gf.Invoke(an, new object[] { "Speed" }) > 0.3f) continue; } catch { }
                    MethodInfo hs = at.GetMethod("HasState", new[] { typeof(int), typeof(int) }), cf = at.GetMethod("CrossFadeInFixedTime", new[] { typeof(string), typeof(float), typeof(int) });
                    int h = Animator_Hash(at, "Idle"), layers = Convert.ToInt32(XGet(an, "layerCount"));
                    for (int l = 0; l < layers; l++) if (hs != null && (bool)hs.Invoke(an, new object[] { l, h })) { cf.Invoke(an, new object[] { "Idle", 0.2f, l }); break; }
                    XCall(an, "SetTrigger", "ForceIdle");
                }
                catch { }
            }
            if (celebPerPlayer) { celebForcedList.RemoveAll(delegate (object q) { return !InGatherActive(q); }); celebForced = celebForcedList.Count > 0; }
            else { celebForcedList.Clear(); celebForced = false; if (celebAllArrived || celebRunners.Count == 0) { try { CelebGatherStop(); } catch { } } }
        }
        void CelebReleaseCheck() { if (celebForcedList.Count > 0 && (!celebForce || Time.realtimeSinceStartup - celebForcedAt > Mathf.Max(1f, celebHold))) CelebRelease(); }
        string CelebName(object p) { object n = XGet(p, "number"), nm = XGet(p, "playerName"); return "#" + n + " " + nm; }
        // what the game itself has set on the players right now (to learn its categories and event names)
        void CelebLogState(string tag)
        {
            if (!celebLog || celebLogged > 300) return;
            foreach (object p in CelebPlayers())
            {
                object cm = XGet(p, "celebrations"); if (cm == null) continue;
                object cat = XCall(cm, "GetCelebrationCategory"), ev = XCall(cm, "GetCelebrationEvent");
                if (cat != null && cat.ToString() != "None") { celebLogged++; PaLog("celebration (" + tag + "): " + CelebName(p) + " offense=" + XGet(p, "onOffense") + " category=" + cat + " event='" + ev + "'"); }
            }
        }
        // side: 1 = home, 2 = away. The game already celebrates (and puts its camera and popup on) the player who made the play, so players who already have a celebration are left alone;
        // the rest of the field gets the supporting category. Never "Touchdown" here: the game's touchdown camera goes to the first player that has it.
        static float celebTurnDelay = 3f; float celebTurnAt; int celebTurnSide; string celebTurnGood = "", celebTurnBad = ""; bool celebTurnLate;
        // the player on the good side who made the turnover: the one the game gave "INTERCEPTION" / "FUMBLE RECOVERY", else whoever holds the ball; he is given that event if the game gave him nothing
        object CelebTurnHolder(int goodSide)
        {
            object hp = null;
            foreach (KeyValuePair<object, bool> kv in celebSnap)
            {
                try
                {
                    object cm = XGet(kv.Key, "celebrations"); string ev = cm == null ? "" : Convert.ToString(XCall(cm, "GetCelebrationEvent"));
                    if (CelebCatOf(kv.Key) != "None" && (string.Equals(ev, "INTERCEPTION", StringComparison.OrdinalIgnoreCase) || string.Equals(ev, "FUMBLE RECOVERY", StringComparison.OrdinalIgnoreCase))) return kv.Key;
                }
                catch { }
            }
            foreach (KeyValuePair<object, bool> kv in celebSnap)
            {
                try
                {
                    int side = kv.Value ? paOff : (paOff == 1 ? 2 : 1); if (side != goodSide) continue;
                    object hb = XCall(kv.Key, "HasBall"); if (!(hb is bool && (bool)hb)) continue; hp = kv.Key; break;
                }
                catch { }
            }
            if (hp != null && CelebCatOf(hp) == "None") { bool pick = paPass && !paInc; CelebSet(hp, pick ? "Generic" : "DefensiveCelebration", pick ? "INTERCEPTION" : "FUMBLE RECOVERY"); }
            return hp;
        }
        void CelebTurnTick(float now)
        {
            if (celebTurnAt <= 0f || now < celebTurnAt) return; celebTurnAt = 0f;
            try { celebTurnLate = true; CelebTeams(celebTurnSide, celebTurnGood, celebTurnBad, "turnover"); } catch (Exception ex) { PaLog("celebration: delayed turnover failed: " + ex.Message); } finally { celebTurnLate = false; }
        }
        void CelebTeams(int goodSide, string goodCat, string badCat, string why)
        {
            if (celebSnap.Count == 0 || paOff == 0) return;
            if (celebTeams == "home" && goodSide != 1) { PaLog("celebration: skipped (" + why + " is not for the home team)"); return; }
            if (celebTeams == "away" && goodSide != 2) return;
            if (why == "turnover" && !celebTurnLate)
            {
                // the player who ended up with the ball goes first, alone: the game's camera and popup land on him. His teammates (and the frustrated offense) follow after a delay, so none of them can take the camera.
                try { object hp = CelebTurnHolder(goodSide); PaLog("celebration: turnover ball holder " + (hp == null ? "not found" : CelebName(hp) + " (" + CelebCatOf(hp) + " '" + Convert.ToString(XCall(XGet(hp, "celebrations"), "GetCelebrationEvent")) + "')")); celebTouched = true; } catch (Exception ex) { PaLog("celebration: holder failed: " + ex.Message); }
                if (celebTurnDelay < 0f) { PaLog("celebration: turnover - nobody else celebrates (celeb_turnover_delay -1)"); return; }
                if (celebTurnDelay > 0f) { celebTurnAt = Time.realtimeSinceStartup + celebTurnDelay; celebTurnSide = goodSide; celebTurnGood = goodCat; celebTurnBad = badCat; return; }
            }
            if (why == "touchdown" && (paTurn || paSt))      // the ball changed hands: the game gave the scorer a different celebration - make it a touchdown one (his camera and popup), and only his
            {
                try { object sc0 = CelebFindScorer(null); if (sc0 != null && CelebCatOf(sc0) != "Touchdown" && CelebSet(sc0, "Touchdown", "TOUCHDOWN")) { celebTouched = true; PaLog("celebration: scorer " + CelebName(sc0) + " -> Touchdown"); } } catch { }
            }
            int n = 0, m = 0, kept = 0; bool skipMates = false; try { skipMates = celebGatherOn && why == "touchdown" && CelebFindScorer(null) != null; } catch { }
            foreach (KeyValuePair<object, bool> kv in celebSnap)
            {
                int side = kv.Value ? paOff : (paOff == 1 ? 2 : 1);
                try
                {
                    if (CelebCatOf(kv.Key) != "None") { kept++; continue; }
                    if (skipMates && side == goodSide) continue; // gather-mates only celebrate once they arrive
                    string cat = side == goodSide ? goodCat : badCat; string ev = cat == celebTeamCat && celebTeamEv.Length > 0 ? celebTeamEv : (cat == celebTeamCat ? "" : CelebEventDefault(cat));
                    if (why == "turnover" && side != goodSide) ev = "";   // the offense after a turnover is frustrated with NO named event: otherwise the camera and popup land on one of them ("FRUSTRATED - ...") instead of the player who made the play
                    if (why == "turnover") ev = "";   // teammates and the frustrated offense celebrate with no named event
                    if (CelebSet(kv.Key, cat, ev)) { celebTouched = true; if (side == goodSide) n++; else m++; }
                }
                catch (Exception ex) { if (celebLogged++ < 5) PaLog("celebration: set failed: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); }
            }
            if (celebGatherOn && why == "touchdown") { try { object sc = CelebFindScorer(null); if (sc != null) { List<object> mates = new List<object>(); foreach (KeyValuePair<object, bool> kv in celebSnap) { int sd = kv.Value ? paOff : (paOff == 1 ? 2 : 1); if (sd == goodSide && kv.Key != sc && CelebCatOf(kv.Key) != "Touchdown") mates.Add(kv.Key); } CelebGatherStart(sc, mates); } else PaLog("gather: no scorer found"); } catch (Exception ex) { PaLog("gather failed: " + ex.Message); } }
            PaLog("celebration: " + why + " -> " + n + " players " + goodCat + ", " + m + " players " + badCat + ", " + kept + " already celebrating (the game's own)");
        }

        // ---- sideline players: idle fidgets + generic celebrations on touchdowns ----
        static bool sideExp; static bool sideOn = true, sideIdle = false, sideCeleb = true, sideDiag = false; static float sideCelebSecs = 8f;
        class SideP { public object p, anim; public Component c; public int side; public float nextIdle, endCeleb; public bool celebrating; }
        static readonly List<SideP> sideList = new List<SideP>(); static int sideScanLogs; static float sideScanAt, sideTickAt; static bool sideLogged;
        void SidelineScan()
        {
            float now = Time.realtimeSinceStartup; if (now < sideScanAt) return; sideScanAt = now + 6f;
            Type t = FindTypeAny("SidelinePlayer"); if (t == null) return;
            List<SideP> nl = new List<SideP>(); int h = 0, a = 0;
            foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(t))
            {
                Component c = o as Component; if (c == null || !c.gameObject.scene.IsValid() || !c.gameObject.activeInHierarchy) continue;
                object an = XGet(c, "anim"); if (an == null) continue;
                SideP sp = null; foreach (SideP e in sideList) if (e.c == c) { sp = e; break; }
                if (sp == null)
                {
                    sp = new SideP(); sp.p = o; sp.c = c; sp.anim = an; sp.nextIdle = now + 2f + (float)celebRng.NextDouble() * 10f;
                    Transform tr = c.transform; int sd = 0; for (int i = 0; i < 8 && tr != null; i++) { string n = tr.name; if (n.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0) { sd = 1; break; } if (n.IndexOf("Away", StringComparison.OrdinalIgnoreCase) >= 0) { sd = 2; break; } tr = tr.parent; }
                    sp.side = sd;
                }
                if (sp.side == 1) h++; else if (sp.side == 2) a++;
                nl.Add(sp);
            }
            int tot = 0, vld = 0, act = 0, wan = 0;
            foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(t)) { tot++; Component c = o as Component; if (c == null || !c.gameObject.scene.IsValid()) continue; vld++; if (!c.gameObject.activeInHierarchy) continue; act++; if (XGet(c, "anim") != null) wan++; }
            // fallback: the SidelineManager's own target list (the players it dresses), animator found on the target or below it
            int fb = 0;
            if (nl.Count == 0)
            {
                Type mt = FindTypeAny("SidelineManager");
                if (mt != null) foreach (UnityEngine.Object mo in Resources.FindObjectsOfTypeAll(mt))
                {
                    Component mc = mo as Component; if (mc == null || !mc.gameObject.scene.IsValid() || !mc.gameObject.activeInHierarchy) continue;
                    int sd = mc.gameObject.name.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : (mc.gameObject.name.IndexOf("Away", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 0);
                    Array tg = XGet(mc, "targets") as Array; if (tg == null) continue;
                    foreach (object to in tg)
                    {
                        Component tc = to as Component; if (tc == null || !tc.gameObject.activeInHierarchy) continue;
                        MethodInfo gci = typeof(Component).GetMethod("GetComponentInChildren", new[] { typeof(Type) }); object an = gci == null ? null : gci.Invoke(tc, new object[] { FindTypeAny("Animator") }); if (an == null) continue;
                        SideP sp = null; foreach (SideP e in sideList) if (e.c == tc) { sp = e; break; }
                        if (sp == null) { sp = new SideP(); sp.p = to; sp.c = tc; sp.anim = an; sp.side = sd; sp.nextIdle = now + 2f + (float)celebRng.NextDouble() * 10f; }
                        nl.Add(sp); fb++; if (sd == 1) h++; else if (sd == 2) a++;
                    }
                }
            }
            if (sideScanLogs < 4) { sideScanLogs++; PaLog("sideline scan: SidelinePlayer instances=" + tot + " in-scene=" + vld + " active=" + act + " with-anim=" + wan + "; manager-target fallback players=" + fb); }
            sideList.Clear(); sideList.AddRange(nl);
            if (!sideLogged && nl.Count > 0) { sideLogged = true; PaLog("sideline: " + nl.Count + " players (" + h + " home, " + a + " away, " + (nl.Count - h - a) + " side unknown)"); }
            if (sideDiag && nl.Count > 0) { sideDiag = false; try { CelebAllParamsAnim(nl[0].anim, "sideline", "first"); SideClips(nl[0]); int di = 0; foreach (SideP e in nl) { Vector3 ep = e.c.transform.position; PaLog("sideline: #" + (di++) + " side=" + e.side + " clip=" + CelebClipName(e.anim) + " pos=" + ep.x.ToString("0.0") + "," + ep.y.ToString("0.00") + "," + ep.z.ToString("0.0")); } } catch (Exception ex) { PaLog("sideline diag failed: " + ex.Message); } }
        }
        void SideClips(SideP sp)
        {
            try
            {
                object rc = XGet(sp.anim, "runtimeAnimatorController"); Array cl = rc == null ? null : XGet(rc, "animationClips") as Array; if (cl == null) { PaLog("sideline: no clip list"); return; }
                StringBuilder sb = new StringBuilder("sideline clips (" + cl.Length + ", idle/sideline/clap/cheer-like): ");
                foreach (object c in cl) { string n = Convert.ToString(XGet(c, "name")); if (System.Text.RegularExpressions.Regex.IsMatch(n, "idle|sideline|sit|clap|cheer|stand|talk|bench|watch", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) sb.Append(n + ", "); }
                PaLog(sb.ToString());
            }
            catch (Exception ex) { PaLog("sideline clips failed: " + ex.Message); }
        }
        bool SidePlay(SideP sp, string[] prefixes)
        {
            Type at = sp.anim.GetType(); MethodInfo hs = at.GetMethod("HasState", new[] { typeof(int), typeof(int) }), cf = at.GetMethod("CrossFadeInFixedTime", new[] { typeof(string), typeof(float), typeof(int) });
            if (hs == null || cf == null) return false; int layers = Convert.ToInt32(XGet(sp.anim, "layerCount"));
            List<KeyValuePair<string, int>> have = new List<KeyValuePair<string, int>>();
            foreach (string pre in prefixes) for (int k = 0; k <= 30; k++) { string nm = k == 0 && pre.EndsWith(" ") ? null : (pre.EndsWith(" ") ? pre + k.ToString("00") : (k == 0 ? pre : null)); if (nm == null) continue; int hh = Animator_Hash(at, nm); for (int l = 0; l < layers; l++) if ((bool)hs.Invoke(sp.anim, new object[] { l, hh })) { have.Add(new KeyValuePair<string, int>(nm, l)); break; } }
            if (have.Count == 0) return false; KeyValuePair<string, int> pick = have[celebRng.Next(have.Count)]; cf.Invoke(sp.anim, new object[] { pick.Key, 0.25f, pick.Value }); return true;
        }
        static readonly string[] sideCelebPre = new[] { "Sitting Clap" };
        static readonly string[] sideIdlePre = new[] { "Idle" };

        // experiment: find out which call actually moves a sideline player (the animator has one Bool 'Sitting' and clips Idle / Sitting Clap / Idle No Animation)
        static float sideExpAt = -1f, sideExpLogAt = -1f;
        void SideExperiment()
        {
            if (sideList.Count < 8) return; PaLog("sideline experiment: #0 CrossFade Idle, #1 Play Idle, #2 Sitting=false, #3 Sitting=true, #4 CrossFade Sitting Clap, #5 Play Sitting Clap, #6 Sitting=false + CrossFade Idle, #7 Sitting=true + CrossFade Sitting Clap");
            try
            {
                for (int i = 0; i < 8; i++)
                {
                    object an = sideList[i].anim; Type at = an.GetType();
                    MethodInfo cf = at.GetMethod("CrossFadeInFixedTime", new[] { typeof(string), typeof(float), typeof(int) }), pl = at.GetMethod("Play", new[] { typeof(string), typeof(int) }), sb = at.GetMethod("SetBool", new[] { typeof(string), typeof(bool) });
                    int layers = Convert.ToInt32(XGet(an, "layerCount")); MethodInfo hs = at.GetMethod("HasState", new[] { typeof(int), typeof(int) });
                    StringBuilder sbd = new StringBuilder("sideline exp #" + i + ": layers=" + layers);
                    for (int l = 0; l < layers; l++) { string ln = ""; try { ln = Convert.ToString(at.GetMethod("GetLayerName", new[] { typeof(int) }).Invoke(an, new object[] { l })); } catch { } sbd.Append(" L" + l + "'" + ln + "' Idle=" + hs.Invoke(an, new object[] { l, Animator_Hash(at, "Idle") }) + " Sitting Clap=" + hs.Invoke(an, new object[] { l, Animator_Hash(at, "Sitting Clap") }) + " NoAnim=" + hs.Invoke(an, new object[] { l, Animator_Hash(at, "Idle No Animation") })); }
                    PaLog(sbd.ToString());
                    if (i == 0) cf.Invoke(an, new object[] { "Idle", 0.25f, 0 });
                    else if (i == 1) pl.Invoke(an, new object[] { "Idle", 0 });
                    else if (i == 2) sb.Invoke(an, new object[] { "Sitting", false });
                    else if (i == 3) sb.Invoke(an, new object[] { "Sitting", true });
                    else if (i == 4) cf.Invoke(an, new object[] { "Sitting Clap", 0.25f, 0 });
                    else if (i == 5) pl.Invoke(an, new object[] { "Sitting Clap", 0 });
                    else if (i == 6) { sb.Invoke(an, new object[] { "Sitting", false }); cf.Invoke(an, new object[] { "Idle", 0.25f, 0 }); }
                    else { sb.Invoke(an, new object[] { "Sitting", true }); cf.Invoke(an, new object[] { "Sitting Clap", 0.25f, 0 }); }
                }
            }
            catch (Exception ex) { PaLog("sideline experiment failed: " + ex.Message); }
            sideExpLogAt = Time.realtimeSinceStartup + 2.5f;
        }
        void SideExpReport()
        {
            for (int i = 0; i < 8 && i < sideList.Count; i++) PaLog("sideline exp result #" + i + ": clip=" + CelebClipName(sideList[i].anim) + " Sitting=" + (XCall(sideList[i].anim, "GetBool", "Sitting")));
        }
        void SidelineCelebrate(int goodSide)
        {
            if (!sideOn || !sideCeleb) return; SidelineScan(); float now = Time.realtimeSinceStartup; int n = 0;
            foreach (SideP sp in sideList) { if (sp.side != goodSide && sp.side != 0) continue; try { object sit = XGet(sp.c, "sitting"); if (sit is bool && (bool)sit) continue; if (SidePlay(sp, sideCelebPre)) { sp.celebrating = true; sp.endCeleb = now + sideCelebSecs + (float)celebRng.NextDouble() * 3f; n++; } } catch { } }
            PaLog("sideline: " + n + " players celebrating (side " + goodSide + ")");
        }
        void SidelineTick()
        {
            if (!sideOn) return; float now = Time.realtimeSinceStartup; if (now < sideTickAt) return; sideTickAt = now + 0.5f; SidelineScan();
            if (sideExp && sideList.Count >= 8) { sideExp = false; SideExperiment(); }
            if (sideExpLogAt > 0f && now >= sideExpLogAt) { sideExpLogAt = -1f; SideExpReport(); }
            foreach (SideP sp in sideList)
            {
                try
                {
                    if (sp.celebrating) { if (now >= sp.endCeleb) { sp.celebrating = false; sp.nextIdle = now + 2f; try { SidePlay(sp, new[] { "Idle No Animation" }); } catch { } } continue; }
                    if (!sideIdle || now < sp.nextIdle) continue; sp.nextIdle = now + 8f + (float)celebRng.NextDouble() * 17f;
                    if (CelebClipName(sp.anim).IndexOf("No Animation", StringComparison.OrdinalIgnoreCase) < 0) continue; SidePlay(sp, sideIdlePre); sp.nextIdle = now + 9999f;
                }
                catch { }
            }
        }

        void CelebFromFlags()
        {
            if (paTd && paSt && paPenCap) PaLog("celebration: skipped (a penalty is on the return touchdown)");
            else if (paTd) { int gs = paSt ? (paOff == 1 ? 2 : 1) : (paTurn ? (paOff == 1 ? 2 : 1) : paOff); CelebTeams(gs, celebTeamCat, "Frustrated", "touchdown"); try { SidelineCelebrate(gs); } catch { } }
            else if (paTurn && !paSt && !paInc) CelebTeams(paOff == 1 ? 2 : 1, "DefensiveCelebration", "Frustrated", "turnover");
        }

        // ---- gather: teammates run over to the scorer and celebrate with him ----
        class CelebRunner { public float slotBest = 1e9f, slotBestAt; public float[] slotJ; public MethodInfo slotGet; public bool slotMode, slotSet; public Vector3[] slotPos; public float[] slotRot; public int slotIdx; public Vector3 slotPosOrig; public float slotRotOrig, slotStillAt; public Vector3 slotLast; public object p; public Vector3 dest; public float ox, oz; public bool arrived; public float lastLog; public object anim; public MethodInfo setFloat; public PropertyInfo rootMotion; public object rootMotionWas; public Vector3 holdPos; public Quaternion holdRot; public bool held; public float heldAt; public MethodInfo getFloat; public MethodInfo setPos; public object rb; public PropertyInfo kin, det; public object kinWas, detWas; public bool frozen, isScorer; public Vector3 faceDir; public Behaviour ai; public bool aiWas; public float lastFace; public PropertyInfo animSpeed; public float loopStart, measureAt, loopEnd; public int loop, loops; public bool done; public string lastState;  public Vector3 cur; public bool curSet, locoOn; public float locoAt;  public PropertyInfo cons, dPos, dRot; public object consWas; public bool consSet;  public bool startOk; public float waitStart;  public bool aiMode; public float aiStart; public Vector3 aiPos0; public MethodInfo setTarget;  public bool nudged; }
        static readonly List<CelebRunner> celebRunners = new List<CelebRunner>();
        static float celebGatherRadius = 2.4f, celebGatherStagger = 1.1f; static bool celebGatherOn = false; static float celebGatherSpeed = 5f, celebGatherMax = 6f, celebGatherStart; static string celebGatherCat = "Generic"; static string celebGatherTest = ""; static object celebScorer; static int celebGatherLogs;
        Vector3 CelebPos(object p) { Component c = p as Component; return c == null ? Vector3.zero : c.transform.position; }
        object CelebFindScorer(string arg)
        {
            int want = -1; if (arg != null && arg.StartsWith("#")) int.TryParse(arg.Substring(1), out want);
            object td = null, goal = null, ball = null;
            foreach (object p in CelebPlayers())
            {
                int num = -1; int.TryParse(Convert.ToString(XGet(p, "number")), out num); if (want >= 0) { if (num == want) return p; continue; }
                if (CelebCatOf(p) == "Touchdown") td = p;
                if (ball == null) { try { object hb = XCall(p, "HasBall"); if (hb is bool && (bool)hb) ball = p; } catch { } }      // whoever is holding the ball (a scoop and score: the defender who ran it in)
                object off = XGet(p, "onOffense"), rg = XGet(p, "reachedGoal"); if (off is bool && (bool)off && rg is bool && (bool)rg && goal == null) goal = p;
            }
            return td != null ? td : (ball != null ? ball : goal);
        }
        // sends the good-side players (everyone on that side except the scorer) to stand around the scorer
        void CelebGatherStart(object scorer, List<object> mates)
        {
            celebRunners.Clear(); celebRingSet = false; celebLastDoneAt = 0f; celebAllArrived = false; celebScorerSeen = false; celebScorerOutAt = -1f; celebScorer = scorer; celebGatherStart = Time.realtimeSinceStartup; celebGatherLogs = 0;
            Vector3 sp = CelebPos(scorer); int n = mates.Count;
            // each player takes the spot on the ring that faces the direction he is coming from, spread out so nobody shares one: straight lines in, no crossing
            float[] ang = new float[n]; int[] ord = new int[n];
            for (int k = 0; k < n; k++) { Vector3 pp = CelebPos(mates[k]); ang[k] = (float)Math.Atan2(pp.z - sp.z, pp.x - sp.x); ord[k] = k; }
            Array.Sort(ord, delegate (int x, int y) { return ang[x].CompareTo(ang[y]); });
            float[] slot = new float[n]; float minSep = 6.2831853f / (n + 1) * 0.9f;
            if (n > 0) { slot[0] = ang[ord[0]]; for (int k = 1; k < n; k++) slot[k] = Math.Max(ang[ord[k]], slot[k - 1] + minSep); if (slot[n - 1] > slot[0] + 6.2831853f - minSep) for (int k = 0; k < n; k++) slot[k] = slot[0] + k * 6.2831853f / n; }
            for (int k = 0; k < n; k++)
            {
                object p = mates[ord[k]]; float rad = celebGatherRadius + (k % 2) * celebGatherStagger;
                CelebRunner r = new CelebRunner(); r.p = p; r.anim = XGet(p, "anim"); if (r.anim != null) { r.setFloat = r.anim.GetType().GetMethod("SetFloat", new[] { typeof(string), typeof(float) }); r.rootMotion = r.anim.GetType().GetProperty("applyRootMotion"); r.getFloat = r.anim.GetType().GetMethod("GetFloat", new[] { typeof(string) }); } r.setPos = p.GetType().GetMethod("SetPosition", new[] { typeof(Vector3) });
                r.ox = (float)Math.Cos(slot[k]) * rad; r.oz = (float)Math.Sin(slot[k]) * rad; r.dest = new Vector3(sp.x + r.ox, CelebPos(p).y, sp.z + r.oz);
                celebRunners.Add(r);
                r.aiStart = Time.realtimeSinceStartup; r.aiPos0 = CelebPos(p);
                if (celebHuddleSlot && SlotInstall(r)) r.slotMode = true;      // the game itself walks him to the ring (same movement as back to the huddle), once his own animation is over
                if (!r.slotMode) { FreezeBody(r); StopAi(r); }      // fallback: manual straight-line run
            }
            celebScorerR = new CelebRunner(); celebScorerR.p = scorer; celebScorerR.isScorer = true; celebScorerR.anim = XGet(scorer, "anim"); if (celebScorerR.anim != null) { celebScorerR.getFloat = celebScorerR.anim.GetType().GetMethod("GetFloat", new[] { typeof(string) }); celebScorerR.rootMotion = celebScorerR.anim.GetType().GetProperty("applyRootMotion"); } celebScorerR.setPos = scorer.GetType().GetMethod("SetPosition", new[] { typeof(Vector3) }); FreezeBody(celebScorerR);
            if (celebRunners.Count > 0) { try { CelebAllParams(celebRunners[0].p, "gather start"); } catch { } }
            celebTouched = true; PaLog("gather: " + n + " players sent to " + CelebName(scorer) + " at (" + sp.x.ToString("0.0") + ", " + sp.z.ToString("0.0") + ")");
        }
        static bool celebHuddleSlot = true, celebHuddleStop = true, celebPrevOver;
        static FieldInfo SlotField(Type t, string n) { for (Type x = t; x != null; x = x.BaseType) { FieldInfo f = x.GetField(n, BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); if (f != null) return f; } return null; }
        // the game walks every player to GetHuddlePosition() (an entry of a static array) after a play: his entry is pointed at his ring spot instead, and put back when he arrives
        bool SlotInstall(CelebRunner r)
        {
            try
            {
                Type t = r.p.GetType(); object ov = XGet(r.p, "onOffense"); bool off = ov is bool && (bool)ov;
                FieldInfo pf = SlotField(t, off ? "offensiveHuddlePositions" : "defensiveHuddlePositions"), rf = SlotField(t, off ? "offensiveHuddleRotations" : "defensiveHuddleRotations");
                MethodInfo gm = null; for (Type x = t; x != null && gm == null; x = x.BaseType) gm = x.GetMethod("GetHuddlePosition", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (pf == null || gm == null) { PaLog("gather: " + CelebName(r.p) + " huddle slot not found (field=" + (pf != null) + ", method=" + (gm != null) + ") - manual run"); return false; }
                Vector3[] arr = pf.GetValue(null) as Vector3[]; float[] rot = rf == null ? null : rf.GetValue(null) as float[]; if (arr == null) return false;
                Vector3 hp = (Vector3)gm.Invoke(r.p, null); int best = -1;
                // the huddle position is (spot + array entry) through some transform: find which entry moves HIM by nudging each one, and how (so any ring spot can be solved for)
                for (int k = 0; k < arr.Length && best < 0; k++)
                {
                    Vector3 o = arr[k]; arr[k] = o + new Vector3(50f, 0f, 0f); Vector3 h1 = (Vector3)gm.Invoke(r.p, null); arr[k] = o;
                    float mx = (h1.x - hp.x) * (h1.x - hp.x) + (h1.z - hp.z) * (h1.z - hp.z); if (mx < 25f) continue;
                    arr[k] = o + new Vector3(0f, 0f, 50f); Vector3 h2 = (Vector3)gm.Invoke(r.p, null); arr[k] = o;
                    float a = (h1.x - hp.x) / 50f, c = (h1.z - hp.z) / 50f, b = (h2.x - hp.x) / 50f, d = (h2.z - hp.z) / 50f;   // hp.x += a*dx + b*dz ; hp.z += c*dx + d*dz
                    float det = a * d - b * c; if (Math.Abs(det) < 0.01f) continue;
                    best = k; r.slotJ = new float[] { d / det, -b / det, -c / det, a / det };   // inverse
                }
                if (best < 0) { Vector3[] cp = (Vector3[])arr.Clone(); StringBuilder sb0 = new StringBuilder(); foreach (Vector3 q in cp) sb0.Append("(" + q.x.ToString("0.0") + "," + q.z.ToString("0.0") + ") "); PaLog("gather: " + CelebName(r.p) + " huddle position (" + hp.x.ToString("0.0") + ", " + hp.z.ToString("0.0") + ") is not driven by any of the " + arr.Length + " slots " + sb0 + "- manual run"); return false; }
                r.slotGet = gm; r.slotPos = arr; r.slotRot = (rot != null && best < rot.Length) ? rot : null; r.slotIdx = best; r.slotPosOrig = arr[best]; if (r.slotRot != null) r.slotRotOrig = rot[best]; r.slotSet = true; r.slotLast = CelebPos(r.p);
                SlotUpdate(r); if (celebLog && celebGatherLogs < 160) { celebGatherLogs++; PaLog("gather: " + CelebName(r.p) + " huddle slot " + best + " -> ring spot"); }
                return true;
            }
            catch (Exception ex) { PaLog("gather: huddle slot failed: " + ex.Message); return false; }
        }
        void SlotUpdate(CelebRunner r)
        {
            if (!r.slotSet || r.slotPos == null) return;
            Vector3 v = r.slotPos[r.slotIdx]; try { Vector3 h = (Vector3)r.slotGet.Invoke(r.p, null); float ex = r.dest.x - h.x, ez = r.dest.z - h.z; r.slotPos[r.slotIdx] = new Vector3(v.x + r.slotJ[0] * ex + r.slotJ[1] * ez, v.y, v.z + r.slotJ[2] * ex + r.slotJ[3] * ez); } catch { }
            if (r.slotRot != null && celebScorer != null) { Vector3 sc0 = CelebPos(celebScorer); r.slotRot[r.slotIdx] = (float)(Math.Atan2(sc0.x - r.dest.x, sc0.z - r.dest.z) * 57.29578); }
        }
        void SlotRestore(CelebRunner r)
        {
            if (!r.slotSet) return; r.slotSet = false;
            try { r.slotPos[r.slotIdx] = r.slotPosOrig; if (r.slotRot != null) r.slotRot[r.slotIdx] = r.slotRotOrig; } catch { }
        }
        bool CelebPlayAnim(object p, string[] states)
        {
            object anim = XGet(p, "anim"); if (anim == null) return false; Type at = anim.GetType();
            MethodInfo hs = at.GetMethod("HasState", new[] { typeof(int), typeof(int) }), cf = at.GetMethod("CrossFadeInFixedTime", new[] { typeof(string), typeof(float), typeof(int) });
            int layers = Convert.ToInt32(XGet(anim, "layerCount"));
            foreach (string st in states) { int h = Animator_Hash(at, st); for (int l = 0; l < layers; l++) if (hs != null && (bool)hs.Invoke(anim, new object[] { l, h })) { cf.Invoke(anim, new object[] { st, 0.2f, l }); return true; } }
            if (celebGatherLogs++ < 3) PaLog("gather: none of the states " + string.Join("/", states) + " exist"); return false;
        }
        // the animator blends Jog -> Run Forward by its "Speed" float (0 idle ... 2 full run)
        void CelebSetSpeed(object p, float v)
        {
            object anim = XGet(p, "anim"); if (anim == null) return;
            MethodInfo m = anim.GetType().GetMethod("SetFloat", new[] { typeof(string), typeof(float) }); if (m != null) m.Invoke(anim, new object[] { "Speed", v });
        }
        void CelebGatherStop() { foreach (CelebRunner r in celebRunners) { try { SlotRestore(r); if (!r.arrived) CelebSetSpeed(r, 0f); ThawBody(r); } catch { } } celebRunners.Clear(); if (celebScorerR != null) { try { ThawBody(celebScorerR); } catch { } celebScorerR = null; } celebScorer = null; }
        void CelebSetSpeed(CelebRunner r, float v) { if (r.setFloat != null && r.anim != null) r.setFloat.Invoke(r.anim, new object[] { "Speed", v }); }
        void CelebGatherTick()
        {
            if (celebRunners.Count == 0 && (celebScorerR == null || celebScorerR.done || !celebPerPlayer)) return;
            float now = Time.realtimeSinceStartup, dt = Time.unscaledDeltaTime; if (dt > 0.1f) dt = 0.1f; bool timeUp = now - celebGatherStart > (celebGatherMax > 0f ? celebGatherMax : 40f);   // 0 = nobody is cut off (40 s safety only)
            Vector3 sp = celebScorer == null ? Vector3.zero : CelebPos(celebScorer); int moving = 0;
            // the scorer: once he stops running (his own celebration starts) he stays on that spot, so the ring around him stays put and everyone keeps facing him
            if (celebScorerR != null)
            {
                CelebRunner sr = celebScorerR; Component sc = sr.p as Component;
                if (celebPerPlayer)
                {
                    // the scorer is on his own: he celebrates his own loops (like every teammate does) and is released when they are over, no matter what the team does
                    if (sc != null && !sr.done)
                    {
                        if (!sr.held) { if (now - celebGatherStart > celebScorerDelay) { StopAi(sr); try { CelebSetSpeed(sr, 0f); } catch { } sr.held = true; sr.holdPos = sc.transform.position; sr.holdRot = sc.transform.rotation; sr.heldAt = now; ThawPhysics(sr); PaLog("gather: scorer " + CelebName(sr.p) + " is celebrating - ring fixed at (" + sr.holdPos.x.ToString("0.0") + ", " + sr.holdPos.z.ToString("0.0") + ")"); } }
                        else { if (celebRingFree) ApplyClipMotion(sr, sc.transform); PlayerCelebTick(sr, now); }
                    }
                    if (sr.held && !sr.done) { sp = sr.holdPos; celebRingC = sr.holdPos; celebRingSet = true; } else if (celebRingSet) sp = celebRingC;
                }
                else if (sc != null)
                {
                    if (!sr.held) { if (!sr.done && now - celebGatherStart > celebScorerDelay) { StopAi(sr); try { CelebSetSpeed(sr, 0f); } catch { } sr.held = true; sr.holdPos = sc.transform.position; sr.holdRot = sc.transform.rotation; sr.heldAt = now; if (celebRingFree) ThawPhysics(sr); PaLog("gather: scorer " + CelebName(sr.p) + " is celebrating - ring fixed at (" + sr.holdPos.x.ToString("0.0") + ", " + sr.holdPos.z.ToString("0.0") + ")"); } }
                    else { if (celebScorerPin && (sc.transform.position - sr.holdPos).sqrMagnitude > 0.0009f) { try { if (sr.setPos != null) sr.setPos.Invoke(sr.p, new object[] { sr.holdPos }); else sc.transform.position = sr.holdPos; } catch { sc.transform.position = sr.holdPos; } } if (celebLog && celebGatherLogs < 80 && now - sr.lastLog > 1.5f) { sr.lastLog = now; celebGatherLogs++; float ssp = -1f; try { if (sr.getFloat != null && sr.anim != null) ssp = (float)sr.getFloat.Invoke(sr.anim, new object[] { "Speed" }); } catch { } PaLog("gather: scorer holds, clip='" + CelebClipName(sr.anim) + "' Speed=" + ssp.ToString("0.00")); }
                    }
                    bool matesDone = true; foreach (CelebRunner q0 in celebRunners) if (!q0.done) { matesDone = false; break; }
                    bool scorerMayGo = now - sr.heldAt >= celebScorerMin && (!celebScorerWait || matesDone);
                    if (sr.held && !sr.done && !scorerMayGo && now - sr.heldAt > 2f && sr.anim != null && now - sr.lastFace > 0.5f)
                    {
                        string scn = CelebClipName(sr.anim);
                        if (scn.IndexOf("Run", StringComparison.OrdinalIgnoreCase) >= 0 || scn.IndexOf("Jog", StringComparison.OrdinalIgnoreCase) >= 0 || scn.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0 || scn.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0) { sr.lastFace = now; try { CelebSetSpeed(sr, 0f); CelebReplay(sr); } catch { } }
                    }
                    if (sr.held && !sr.done && celebRingFree && !celebScorerPin) ApplyClipMotion(sr, sc.transform);   // the scorer is free too: he moves with his own celebration
                    if (sr.held && !sr.done && now - sr.heldAt > 2f && sr.getFloat != null && sr.anim != null)
                    {
                        float sps = 0f; try { sps = (float)sr.getFloat.Invoke(sr.anim, new object[] { "Speed" }); } catch { }
                        if (sps > 0.5f && !scorerMayGo) { if (now - sr.lastFace > 0.5f) { sr.lastFace = now; try { CelebSetSpeed(sr, 0f); CelebReplay(sr); } catch { } } }   // his clip is over but teammates are still celebrating: he keeps celebrating (another clip), he does not jog
                        else if (sps > 0.5f) { if (!sr.locoOn) { sr.locoOn = true; sr.locoAt = now; } else if (now - sr.locoAt > 0.5f) { PaLog("gather: the scorer's celebration is over (his legs are running again) - he heads back to the huddle"); sr.done = true; sr.held = false; try { CelebReleaseOne(sr.p); } catch { } ThawBody(sr); } }
                        else sr.locoOn = false;
                    }
                    if (sr.held) { sp = sr.holdPos; celebRingC = sr.holdPos; celebRingSet = true; } else if (sr.done && celebRingSet) sp = celebRingC;
                    if (celebPerPlayer && sr.held && !sr.done)
                    {
                        bool allT = true; foreach (CelebRunner q in celebRunners) if (!q.done) { allT = false; break; }
                        string why = null;
                        if (allT && now - sr.heldAt >= celebScorerMin && (celebLastDoneAt > 0f ? now - celebLastDoneAt > 2f && now - sr.heldAt > 3f : now - sr.heldAt > 12f)) why = "his teammates are back at the huddle";
                        else if (now - sr.heldAt > 25f) why = "he has celebrated for 25 s";
                        if (why != null) { PaLog("gather: scorer let go (" + why + ")"); celebScorerSeen = false; sr.done = true; sr.held = false; try { CelebReleaseOne(sr.p); } catch { } ThawBody(sr); }
                    }
                    // everyone goes back to the huddle when the scorer's own celebration clip is over (celeb_seconds is only the ceiling)
                    if (sr.held && celebEndWithScorer && now >= celebScorerNext && sr.anim != null)
                    {
                        celebScorerNext = now + 0.2f; string cn = CelebClipName(sr.anim);
                        if (cn.IndexOf("Celebration", StringComparison.OrdinalIgnoreCase) >= 0 || cn.IndexOf("Victory", StringComparison.OrdinalIgnoreCase) >= 0) { celebScorerSeen = true; celebScorerOutAt = -1f; }
                        else if (celebScorerSeen && now - sr.heldAt >= celebScorerMin && (!celebScorerWait || !celebPerPlayer || AllMatesDone())) { if (celebScorerOutAt < 0f) celebScorerOutAt = now; else if (now - celebScorerOutAt > 0.6f) { celebScorerSeen = false; if (celebPerPlayer) { PaLog("gather: the scorer's celebration is over - he heads back to the huddle"); sr.done = true; sr.held = false; try { CelebReleaseOne(sr.p); } catch { } ThawBody(sr); } else { PaLog("gather: the scorer's celebration is over - everyone goes back to the huddle"); CelebRelease(); CelebGatherStop(); return; } } }
                    }
                }
            }
            foreach (CelebRunner r in celebRunners)
            {
                Component c = r.p as Component; if (c == null) { r.arrived = true; continue; }
                Transform tr = c.transform;
                if (r.arrived)
                {
                    // arrived: stand exactly where he stopped, facing the scorer, so the celebration clip can not slide him around (root motion / the game's own after-play movement)
                    if (r.held)
                    {
                        if (celebPerPlayer && PlayerCelebTick(r, now)) continue;   // his own animation(s) finished: he was just let go
                        // the game starts walking him back to the huddle (its Speed goes up): let go, instead of making him run in place against the hold
                        if (!celebHoldAi && now - r.heldAt > 1f && r.getFloat != null && r.anim != null && (float)r.getFloat.Invoke(r.anim, new object[] { "Speed" }) > 0.3f) { ReleaseHold(r); continue; }
                        if (celebPathLog && now - r.lastLog > 0.5f && celebGatherLogs < 160) { r.lastLog = now; celebGatherLogs++; PaLog("ring: " + CelebName(r.p) + " moved " + (tr.position - r.holdPos).magnitude.ToString("0.00") + " from his arrival spot, clip='" + CelebClipName(r.anim) + "' rootMotion=" + (r.rootMotion != null && r.anim != null ? r.rootMotion.GetValue(r.anim, null) : null) + " kinematic=" + (r.rb != null && r.kin != null ? r.kin.GetValue(r.rb, null) : null)); }
                        if (celebRingFree)
                        {
                            // the game's own movement script swallows root motion (OnAnimatorMove), so the clip's motion is applied by hand: he moves with his celebration
                            try
                            {
                                if (r.anim != null) { if (r.dPos == null) { r.dPos = r.anim.GetType().GetProperty("deltaPosition"); r.dRot = r.anim.GetType().GetProperty("deltaRotation"); }
                                    if (r.dPos != null) { Vector3 dp = (Vector3)r.dPos.GetValue(r.anim, null); dp.y = 0f; if (dp.sqrMagnitude > 0.0000001f && dp.magnitude < 0.6f) { Vector3 np2 = tr.position + dp; if (r.setPos != null) r.setPos.Invoke(r.p, new object[] { np2 }); else tr.position = np2; } }
                                    if (r.dRot != null) { Quaternion dq = (Quaternion)r.dRot.GetValue(r.anim, null); { MethodInfo qm = typeof(Quaternion).GetMethod("op_Multiply", new[] { typeof(Quaternion), typeof(Quaternion) }); if (qm != null) SetRot(r, (Quaternion)qm.Invoke(null, new object[] { dq, tr.rotation })); } } }
                            }
                            catch { }
                            continue;   // free: he celebrates wherever the animation takes him
                        }
                        if ((tr.position - r.holdPos).sqrMagnitude > 0.0025f) { try { if (r.setPos != null) r.setPos.Invoke(r.p, new object[] { r.holdPos }); else tr.position = r.holdPos; } catch { tr.position = r.holdPos; } }
                        Vector3 fd = sp - tr.position; fd.y = 0f; float fm = fd.magnitude;
                        if (fm > 0.05f) { fd = fd / fm; if (r.faceDir.x * fd.x + r.faceDir.z * fd.z < 0.996f || now - r.lastFace > 0.25f) { r.lastFace = now; r.faceDir = fd; r.holdRot = Quaternion.LookRotation(fd, Vector3.up); SetRot(r, r.holdRot); } }
                    }
                    continue;
                }
                if (r.slotMode && !r.arrived)
                {
                    // the game's own movement walks him (after his current animation has finished); we only keep his slot on the ring spot
                    if (celebScorer != null) { r.dest = new Vector3(sp.x + r.ox, tr.position.y, sp.z + r.oz); SlotUpdate(r); }
                    Vector3 dd = r.dest - tr.position; dd.y = 0f; float ddist = dd.magnitude;
                    if ((tr.position - r.slotLast).magnitude > 0.05f) { r.slotLast = tr.position; r.slotStillAt = now; } else if (r.slotStillAt <= 0f) r.slotStillAt = now;
                    bool close = ddist < 0.8f || (ddist < 2.5f && r.slotStillAt > 0f && now - r.slotStillAt > 1f);
                    if ((close || timeUp) && !(celebScorer != null && celebScorerR != null && !celebScorerR.held && !timeUp)) { r.slotMode = false; SlotRestore(r); r.arrived = true; FaceAndCelebrate(r, sp); continue; }
                    if (ddist < r.slotBest - 0.7f) { r.slotBest = ddist; r.slotBestAt = now; } else if (r.slotBestAt <= 0f) r.slotBestAt = r.aiStart;
                    if ((now - r.aiStart > 9f && (tr.position - r.aiPos0).magnitude < 0.5f) || (now - r.aiStart > 6f && now - r.slotBestAt > 6f))   // not moving, or not getting any closer to the ring (the game walks him elsewhere)
                    {
                        r.slotMode = false; SlotRestore(r); if (celebLog && celebGatherLogs < 160) { celebGatherLogs++; PaLog("gather: " + CelebName(r.p) + " did not move with the game's own movement - using the manual run instead"); }
                        FreezeBody(r); StopAi(r); r.waitStart = 0f;
                    }
                    else { moving++; if (celebLog && celebGatherLogs < 24 && now - r.lastLog > 1f) { r.lastLog = now; celebGatherLogs++; PaLog("gather: " + CelebName(r.p) + " dist=" + ddist.ToString("0.0") + " clip='" + CelebClipName(r.anim) + "' (game movement)"); } continue; }
                }
                if (!r.curSet) { r.cur = tr.position; r.curSet = true; } Vector3 pos = r.cur; pos.y = tr.position.y; if (celebScorer != null) r.dest = new Vector3(sp.x + r.ox, pos.y, sp.z + r.oz); Vector3 d = r.dest - pos; d.y = 0; float dist = d.magnitude;
                if (dist < 0.3f || timeUp) { r.arrived = true; try { CelebSetSpeed(r, 0f); SetAnimSpeed(r, 1f); } catch { } FaceAndCelebrate(r, sp); continue; }
                if (!r.startOk)
                {
                    // he does not move until his current animation has run into a walk / jog / run (never idle-and-sliding): ask for the run, turn toward the scorer, and wait for the animator to get there
                    if (r.waitStart <= 0f) r.waitStart = now;
                    try { RunAnim(r); SetRot(r, Quaternion.LookRotation(d / dist, Vector3.up)); } catch { }
                    string wcn = CelebClipName(r.anim); bool loco = (wcn.IndexOf("Run", StringComparison.OrdinalIgnoreCase) >= 0 || wcn.IndexOf("Jog", StringComparison.OrdinalIgnoreCase) >= 0 || wcn.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0 || wcn.IndexOf("Sprint", StringComparison.OrdinalIgnoreCase) >= 0) && wcn.IndexOf("Stop", StringComparison.OrdinalIgnoreCase) < 0;
                    if (!loco && !r.nudged && now - r.waitStart > Mathf.Min(1.5f, celebStartWait * 0.5f) && wcn.IndexOf("Stop", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        // a stop-running clip can hold for seconds: after a moment, let the animator out of it (the run is already requested through Speed)
                        r.nudged = true; try { XCall(r.anim, "SetTrigger", "ForceIdle"); } catch { }
                    }
                    if (loco || now - r.waitStart > celebStartWait) { r.startOk = true; r.cur = tr.position; if (celebLog && celebGatherLogs < 160) { celebGatherLogs++; PaLog("gather: " + CelebName(r.p) + " starts moving after " + (now - r.waitStart).ToString("0.0") + " s (clip '" + wcn + "'" + (loco ? "" : ", waited the maximum") + ")"); } }
                    else { moving++; continue; }
                }
                moving++; Vector3 np = pos + d / dist * Mathf.Min(dist, celebGatherSpeed * dt); np.y = pos.y; r.cur = np;
                try { if (r.setPos != null) r.setPos.Invoke(r.p, new object[] { np }); else tr.position = np; } catch { tr.position = np; }
                try { RunAnim(r); } catch { }
                if (celebPathLog && celebPathN < 140 && r == celebRunners[0]) { celebPathN++; Vector3 tp = tr.position; PaLog("path: t=" + now.ToString("0.000") + " dt=" + dt.ToString("0.000") + " cur=(" + r.cur.x.ToString("0.00") + "," + r.cur.z.ToString("0.00") + ") tr=(" + tp.x.ToString("0.00") + "," + tp.z.ToString("0.00") + ") dest=(" + r.dest.x.ToString("0.00") + "," + r.dest.z.ToString("0.00") + ") yaw=" + tr.eulerAngles.y.ToString("0") + " speedParam=" + (r.getFloat != null ? r.getFloat.Invoke(r.anim, new object[] { "Speed" }) : null)); }
                try { SetRot(r, Quaternion.LookRotation(d / dist, Vector3.up)); } catch { }
                if (celebLog && celebGatherLogs < 12 && now - r.lastLog > 0.7f) { r.lastLog = now; celebGatherLogs++; PaLog("gather: " + CelebName(r.p) + " dist=" + dist.ToString("0.0")); }
            }
            if (celebPerPlayer)
            {
                bool allDone = true; foreach (CelebRunner q in celebRunners) if (!q.done) { allDone = false; break; }
                if (allDone && (celebScorerR == null || celebScorerR.done || !celebEndWithScorer)) { CelebGatherStop(); return; }
            }
            if (moving == 0 && !celebAllArrived) { celebAllArrived = true; PaLog("gather: everyone has arrived (" + (now - celebGatherStart).ToString("0.0") + " s)"); }
        }

        // measure how fast players really move for a given animator Speed (to match the gather jog to the game's own run)
        static readonly Dictionary<object, KeyValuePair<Vector3, float>> calLast = new Dictionary<object, KeyValuePair<Vector3, float>>(); static readonly float[] calSum = new float[13]; static readonly int[] calN = new int[13]; static float calAt, calLogAt;
        void CelebSpeedCalTick()
        {
            if (!celebSpeedLog) return; float now = Time.realtimeSinceStartup; if (now < calAt) return; calAt = now + 0.25f;
            foreach (object p in CelebPlayers())
            {
                try
                {
                    object an = XGet(p, "anim"); if (an == null) continue; Vector3 pos = CelebPos(p); KeyValuePair<Vector3, float> last;
                    if (calLast.TryGetValue(p, out last) && now - last.Value < 0.6f && !InGatherActive(p))
                    {
                        float v = new Vector3(pos.x - last.Key.x, 0f, pos.z - last.Key.z).magnitude / (now - last.Value); float sp = (float)an.GetType().GetMethod("GetFloat", new[] { typeof(string) }).Invoke(an, new object[] { "Speed" });
                        int b = (int)Math.Round(sp / 0.25f); if (b >= 1 && b <= 12 && v < 14f) { calSum[b] += v; calN[b]++; }
                    }
                    calLast[p] = new KeyValuePair<Vector3, float>(pos, now);
                }
                catch { }
            }
            if (now > calLogAt) { calLogAt = now + 10f; StringBuilder sb = new StringBuilder("speedcal (yards/s at animator Speed):"); bool any = false; for (int b = 1; b <= 12; b++) if (calN[b] >= 4) { any = true; sb.Append(" " + (b * 0.25f).ToString("0.00") + "=" + (calSum[b] / calN[b]).ToString("0.0") + "(n" + calN[b] + ")"); } if (any) PaLog(sb.ToString()); }
        }
        static bool celebAllArrived;
        void ApplyClipMotion(CelebRunner r, Transform tr)
        {
            try
            {
                if (r.anim == null) return; if (r.dPos == null) { r.dPos = r.anim.GetType().GetProperty("deltaPosition"); r.dRot = r.anim.GetType().GetProperty("deltaRotation"); }
                if (r.dPos != null) { Vector3 dp = (Vector3)r.dPos.GetValue(r.anim, null); dp.y = 0f; if (dp.sqrMagnitude > 0.0000001f && dp.magnitude < 0.6f) { Vector3 np2 = tr.position + dp; if (r.setPos != null) r.setPos.Invoke(r.p, new object[] { np2 }); else tr.position = np2; } }
                if (r.dRot != null) { Quaternion dq = (Quaternion)r.dRot.GetValue(r.anim, null); MethodInfo qm = typeof(Quaternion).GetMethod("op_Multiply", new[] { typeof(Quaternion), typeof(Quaternion) }); if (qm != null) SetRot(r, (Quaternion)qm.Invoke(null, new object[] { dq, tr.rotation })); }
            }
            catch { }
        } static int celebPathN;
        bool AllMatesDone() { foreach (CelebRunner q in celebRunners) if (!q.done) return false; return true; }
        bool InGatherActive(object p)
        {
            foreach (CelebRunner r in celebRunners) if (r.p == p && !r.done) return true;
            return celebScorerR != null && celebScorerR.p == p && !celebScorerR.done;
        }
        void SetAnimSpeed(CelebRunner r, float f)
        {
            if (r.anim == null) return; if (r.animSpeed == null) r.animSpeed = r.anim.GetType().GetProperty("speed"); if (r.animSpeed != null) r.animSpeed.SetValue(r.anim, f, null);
        }
        // one run animation, one direction: the jog plays at gather speed (speed 1 = the speed the legs were tuned for), and the steering inputs are zeroed so nothing but the straight line steers him
        void RunAnim(CelebRunner r)
        {
            float v = celebGatherSpeed;
            // measured in game: animator Speed 2.0 (full run) = 6.7 yards/s, so the legs match the gather speed when Speed = v / 3.35; above 6.7 yd/s the playback itself is sped up
            if (!celebAnimSync) CelebSetSpeed(r, Mathf.Clamp(v * celebAnimK, 0.3f, 2f));
            else { CelebSetSpeed(r, Mathf.Clamp(v / 3.35f, 0.3f, 2f)); SetAnimSpeed(r, Mathf.Max(1f, v / 6.7f) * celebAnimScale); }
            if (r.setFloat != null && r.anim != null) { r.setFloat.Invoke(r.anim, new object[] { "Direction", 0f }); r.setFloat.Invoke(r.anim, new object[] { "Angle", 0f }); }
        }
        float CelebStateLen(object anim)
        {
            try { MethodInfo gs = anim.GetType().GetMethod("GetCurrentAnimatorStateInfo", new[] { typeof(int) }); object si = gs.Invoke(anim, new object[] { 0 }); return Convert.ToSingle(XGet(si, "length")); } catch { return -1f; }
        }
        // time in the ring = a whole number of his own celebration animations; when the last one ends he is let go (true = he was released)
        bool PlayerCelebTick(CelebRunner r, float now)
        {
            if (r.loops <= 0) { r.loops = celebLoopsMin >= celebLoopsMax ? celebLoopsMin : celebRng.Next(celebLoopsMin, celebLoopsMax + 1); r.loop = 1; r.loopStart = r.heldAt; r.measureAt = r.heldAt + 0.35f; r.loopEnd = 0f; }
            if (r.loopEnd <= 0f)
            {
                if (now < r.measureAt) return false;
                if (r.anim != null && CelebClipName(r.anim).IndexOf("Celebration", StringComparison.OrdinalIgnoreCase) < 0 && now - r.loopStart < 2f) { r.measureAt = now + 0.15f; return false; }
                float L = CelebStateLen(r.anim); if (L < 0.3f || L > 30f) L = 3f;
                r.loopEnd = r.loopStart + 0.15f + L; if (celebLog) { PaLog("gather: " + CelebName(r.p) + " celebration lasts " + L.ToString("0.0") + " s (loop " + r.loop + " of " + r.loops + ")"); }
                return false;
            }
            if (now < r.loopEnd) return false;
            if (r.loop < r.loops) { r.loop++; r.loopStart = now; r.loopEnd = 0f; r.measureAt = now + 0.35f; try { CelebReplay(r); } catch { } return false; }
            r.done = true; r.held = false; celebLastDoneAt = now; try { CelebReleaseOne(r.p); } catch { } ThawBody(r);
            if (celebLog) { PaLog("gather: " + CelebName(r.p) + " finished celebrating - back to the huddle"); }
            return true;
        }
        // another Generic Celebration clip (a different one when there are several)
        void CelebReplay(CelebRunner r)
        {
            object anim = r.anim; if (anim == null) return; Type at = anim.GetType();
            MethodInfo hs = at.GetMethod("HasState", new[] { typeof(int), typeof(int) }), cf = at.GetMethod("CrossFadeInFixedTime", new[] { typeof(string), typeof(float), typeof(int) });
            string pre = celebGatherCat == "Touchdown" ? "TD Celebration " : "Generic Celebration "; List<string> have = new List<string>();
            for (int k = 1; k <= 30; k++) { string nm = pre + k.ToString("00"); int hh = Animator_Hash(at, nm); if (hs != null && (bool)hs.Invoke(anim, new object[] { 0, hh })) have.Add(nm); }
            if (have.Count == 0) return; if (have.Count > 1 && r.lastState != null) have.Remove(r.lastState);
            string st = have[celebRng.Next(have.Count)]; r.lastState = st; cf.Invoke(anim, new object[] { st, 0.15f, 0 });
        }
        // one player's end of celebration: clear it and put him back to idle, so the game's own AI can walk him to the huddle
        class RelG { public object p; public float until, checkAt; public Vector3 last; public bool fixedUp; }
        static readonly List<RelG> celebRel = new List<RelG>();
        // a released player whose legs run but who is not getting anywhere is put back to idle (the game's AI sometimes has nowhere to send him)
        void CelebRelGuardTick()
        {
            if (celebRel.Count == 0) return; float now = Time.realtimeSinceStartup;
            for (int i = celebRel.Count - 1; i >= 0; i--)
            {
                RelG g = celebRel[i]; if (now > g.until) { celebRel.RemoveAt(i); continue; } if (now < g.checkAt) continue; g.checkAt = now + 1f;
                try
                {
                    object an = XGet(g.p, "anim"); if (an == null) continue; Vector3 pos = CelebPos(g.p); float moved = (pos - g.last).magnitude; g.last = pos;
                    float sp = (float)an.GetType().GetMethod("GetFloat", new[] { typeof(string) }).Invoke(an, new object[] { "Speed" });
                    if (sp > 0.5f && moved < 0.3f && now > g.until - 7f)
                    {
                        an.GetType().GetMethod("SetFloat", new[] { typeof(string), typeof(float) }).Invoke(an, new object[] { "Speed", 0f }); XCall(an, "SetTrigger", "ForceIdle");
                        if (!g.fixedUp) { g.fixedUp = true; PaLog("gather: " + CelebName(g.p) + " was running in place after his celebration - back to idle"); }
                    }
                }
                catch { }
            }
        }
        void CelebReleaseOne(object p)
        {
            try { RelG g = new RelG(); g.p = p; g.until = Time.realtimeSinceStartup + 8f; g.checkAt = Time.realtimeSinceStartup + 1.5f; g.last = CelebPos(p); celebRel.Add(g); } catch { }
            celebForcedList.Remove(p); if (celebForcedList.Count == 0) celebForced = false;
            XCall(p, "ResetCelebration"); try { MethodInfo rg = p.GetType().GetMethod("SetReachedGoal", new[] { typeof(bool) }); if (rg != null) rg.Invoke(p, new object[] { false }); } catch { }   // he is no longer 'at his goal' (the ring spot): the game sends him on to the huddle
            object an = XGet(p, "anim"); if (an == null) return; Type at = an.GetType();
            MethodInfo hs = at.GetMethod("HasState", new[] { typeof(int), typeof(int) }), cf = at.GetMethod("CrossFadeInFixedTime", new[] { typeof(string), typeof(float), typeof(int) });
            int h = Animator_Hash(at, "Idle"), layers = Convert.ToInt32(XGet(an, "layerCount"));
            for (int l = 0; l < layers; l++) if (hs != null && (bool)hs.Invoke(an, new object[] { l, h })) { cf.Invoke(an, new object[] { "Idle", 0.2f, l }); break; }
            XCall(an, "SetTrigger", "ForceIdle");
        }
        // while a celebration is staged the bodies must not push each other (a ring of 10 players overlaps, so physics shoves them around = jitter, and shoves the scorer out of the circle)
        void FreezeBody(CelebRunner r)
        {
            if (r.frozen) return; r.frozen = true;
            try
            {
                r.rb = XGet(r.p, "rigidbd"); if (r.rb != null) { Type rt = r.rb.GetType(); r.kin = rt.GetProperty("isKinematic"); r.det = rt.GetProperty("detectCollisions"); if (r.kin != null) { r.kinWas = r.kin.GetValue(r.rb, null); r.kin.SetValue(r.rb, true, null); } if (r.det != null) { r.detWas = r.det.GetValue(r.rb, null); r.det.SetValue(r.rb, false, null); } }
                if (r.rootMotion != null && r.anim != null && r.rootMotionWas == null) { r.rootMotionWas = r.rootMotion.GetValue(r.anim, null); r.rootMotion.SetValue(r.anim, false, null); }
            }
            catch { }
        }
        void ThawBody(CelebRunner r)
        {
            r.frozen = false;   // (no early return: in huddle-slot mode he was never frozen, but his AI / constraints still have to be given back)
            try { if (r.consSet && r.cons != null && r.consWas != null && r.rb != null) { r.cons.SetValue(r.rb, r.consWas, null); r.consSet = false; } } catch { }
            try { SetAnimSpeed(r, 1f); } catch { }
            try
            {
                if (r.rb != null) { if (r.kin != null && r.kinWas != null) r.kin.SetValue(r.rb, r.kinWas, null); if (r.det != null && r.detWas != null) r.det.SetValue(r.rb, r.detWas, null); }
                if (r.rootMotion != null && r.anim != null && r.rootMotionWas != null) { r.rootMotion.SetValue(r.anim, r.rootMotionWas, null); r.rootMotionWas = null; }
            }
            catch { }
            try { if (r.ai != null) { r.ai.enabled = r.aiWas; r.ai = null; } } catch { }
        }
        // turn a player: the transform alone is not enough, the physics body (and the game's AI) pull the rotation back, so set the rigidbody too
        static PropertyInfo celebRbRot;
        void SetRot(CelebRunner r, Quaternion q)
        {
            try { Component c = r.p as Component; if (c != null) c.transform.rotation = q; } catch { }
            try
            {
                if (r.rb == null) r.rb = XGet(r.p, "rigidbd");
                if (r.rb != null) { if (celebRbRot == null) celebRbRot = r.rb.GetType().GetProperty("rotation"); if (celebRbRot != null) celebRbRot.SetValue(r.rb, q, null); }
            }
            catch { }
        }
        string CelebClipName(object anim)
        {
            try { MethodInfo ci = anim.GetType().GetMethod("GetCurrentAnimatorClipInfo", new[] { typeof(int) }); Array ca = ci == null ? null : ci.Invoke(anim, new object[] { 0 }) as Array; if (ca == null) return ""; foreach (object c in ca) { if (Convert.ToSingle(XGet(c, "weight")) > 0.4f) return Convert.ToString(XGet(XGet(c, "clip"), "name")); } } catch { }
            return "";
        }
        static float celebLastDoneAt; static bool sfxTdHomeLast; static float sfxTdDecidedAt = -999f; static bool celebPerPlayer = true, celebAnimSync = true, celebRingSet; static int celebLoopsMin = 1, celebLoopsMax = 1; static Vector3 celebRingC;
        static CelebRunner celebScorerR; static bool celebHoldAi = true, celebEndWithScorer = true; static float celebAnimK = 0.5f; static bool celebScorerSeen; static float celebScorerOutAt = -1f, celebScorerNext; static float celebScorerDelay = 0.6f;
        void StopAi(CelebRunner r) { if (!celebHoldAi || r.ai != null) return; try { Behaviour b = r.p as Behaviour; if (b != null) { r.ai = b; r.aiWas = b.enabled; b.enabled = false; } } catch { } }
        static float celebStartWait = 3f; static bool celebGatherAi = false; static bool celebRingFree = true, celebScorerPin = false, celebScorerWait = true, celebPathLog, celebSpeedLog; static float celebScorerMin = 10f, celebAnimScale = 1f;
        // physics and root motion back on (the clip may move him), but the game's AI stays off until he is released
        void ThawPhysics(CelebRunner r)
        {
            try
            {
                if (r.rb == null) r.rb = XGet(r.p, "rigidbd");
                if (r.rb != null) { if (r.kin != null && r.kinWas != null) r.kin.SetValue(r.rb, r.kinWas, null); if (r.det != null && r.detWas != null) r.det.SetValue(r.rb, r.detWas, null); }
                if (r.rootMotion != null && r.anim != null) { r.rootMotion.SetValue(r.anim, true, null); }   // free: the clip may move him
                SetAnimSpeed(r, 1f);
                if (r.rb != null && !r.consSet)
                {
                    r.consSet = true; r.cons = r.rb.GetType().GetProperty("constraints");
                    if (r.cons != null) { r.consWas = r.cons.GetValue(r.rb, null); if (celebLog && celebGatherLogs < 160) { celebGatherLogs++; PaLog("ring: " + CelebName(r.p) + " rigidbody constraints were " + r.consWas + " - position freeze cleared"); } try { r.cons.SetValue(r.rb, Enum.ToObject(r.cons.PropertyType, 84), null); } catch { } }   // 84 = height (Y) and X/Z rotation stay locked (the game's 116 minus the turn), so he can move but never sinks or tips over
                }
            }
            catch { }
        }
        void ReleaseHold(CelebRunner r) { r.held = false; ThawBody(r); }
        void FaceAndCelebrate(CelebRunner r, Vector3 sp)
        {
            try { Component c = r.p as Component; Vector3 d = sp - c.transform.position; d.y = 0; if (d.sqrMagnitude > 0.01f) SetRot(r, Quaternion.LookRotation(d.normalized, Vector3.up)); r.holdPos = c.transform.position; r.holdRot = c.transform.rotation; r.held = true; r.heldAt = Time.realtimeSinceStartup; } catch { }
            if (celebRingFree) ThawPhysics(r); else FreezeBody(r); StopAi(r);
            try { CelebSet(r.p, celebGatherCat, CelebEventDefault(celebGatherCat)); } catch (Exception ex) { PaLog("gather: celebrate failed: " + ex.Message); }
        }
        void CelebGatherTest(string arg)
        {
            object sc = CelebFindScorer(arg); if (sc == null) { PaLog("celeb_gather_test: no scorer found - say '#<jersey number>'"); return; }
            object so = XGet(sc, "onOffense"); bool soff = so is bool && (bool)so; List<object> mates = new List<object>();
            foreach (object p in CelebPlayers()) { if (p == sc) continue; object o = XGet(p, "onOffense"); if ((o is bool && (bool)o) == soff) mates.Add(p); }
            CelebGatherStart(sc, mates);
        }

        // every parameter and its value for one player's animator (to learn which ones drive running)
        void CelebAllParams(object p, string tag) { object an = XGet(p, "anim"); if (an != null) CelebAllParamsAnim(an, tag, CelebName(p)); }
        void CelebAllParamsAnim(object anim, string tag, string who)
        {
            Array pars = XGet(anim, "parameters") as Array; if (pars == null) return;
            StringBuilder sb = new StringBuilder("animparams " + tag + " " + who + ": ");
            foreach (object pr in pars)
            {
                string nm = Convert.ToString(XGet(pr, "name")), ty = Convert.ToString(XGet(pr, "type")); string val = "";
                try { if (ty != "Trigger") { MethodInfo gm = anim.GetType().GetMethod(ty == "Int" ? "GetInteger" : ty == "Float" ? "GetFloat" : "GetBool", new[] { typeof(string) }); object v = gm.Invoke(anim, new object[] { nm }); val = "=" + (v is float ? ((float)v).ToString("0.###", CultureInfo.InvariantCulture) : Convert.ToString(v)); } } catch { }
                sb.Append(nm + ":" + ty + val + ", ");
            }
            try { MethodInfo ci = anim.GetType().GetMethod("GetCurrentAnimatorClipInfo", new[] { typeof(int) }); Array ca = ci == null ? null : ci.Invoke(anim, new object[] { 0 }) as Array; if (ca != null) { sb.Append(" | clips:"); foreach (object c in ca) sb.Append(" " + XGet(XGet(c, "clip"), "name") + "@" + Convert.ToSingle(XGet(c, "weight")).ToString("0.##", CultureInfo.InvariantCulture)); } } catch { }
            PaLog(sb.ToString());
        }
        static bool celebParamsLog = false; static float celebParamsNext; static readonly Dictionary<object, Vector3> celebLastPos = new Dictionary<object, Vector3>(); static int celebParamsCount;
        void CelebParamsTick()
        {
            if (!celebParamsLog || Time.realtimeSinceStartup < celebParamsNext || celebParamsCount > 40) return; celebParamsNext = Time.realtimeSinceStartup + 1f;
            object best = null; float bd = 0.8f;
            foreach (object p in CelebPlayers()) { Vector3 pos = CelebPos(p); Vector3 last; if (celebLastPos.TryGetValue(p, out last)) { float d = (pos - last).magnitude; if (d > bd) { bd = d; best = p; } } celebLastPos[p] = pos; }
            if (best != null) { celebParamsCount++; CelebAllParams(best, "fastest (moved " + bd.ToString("0.0") + " in 1 s)"); }
        }
        // what the game's animator and celebration manager look like right now (to see why a celebration does not play)
        void CelebDiag(string who)
        {
            object first = null; foreach (object p in CelebPlayers()) { object off = XGet(p, "onOffense"); bool o = off is bool && (bool)off; if (who == "all" || (who == "offense" && o) || (who == "defense" && !o)) { first = p; break; } }
            if (first == null) return;
            object cm = XGet(first, "celebrations"); StringBuilder sb = new StringBuilder("celeb diag " + CelebName(first) + ": ");
            if (cm != null) { sb.Append("celebrationValue=" + XGet(cm, "celebrationValue") + ", category=" + XGet(cm, "celebrationCategory") + ", event=" + XGet(cm, "celebrationEvent") + "; "); }
            sb.Append("afterPlayInstructionsGiven=" + XGet(first, "afterPlayInstructionsGiven") + ", isOnGround=" + XGet(first, "isOnGround") + ", reachedGoal=" + XGet(first, "reachedGoal") + "; ");
            Type cmT = cm == null ? null : cm.GetType();
            if (cmT != null) foreach (string f in new[] { "touchdown", "generic", "frustrated", "defensiveCelebration", "firstDown", "qbCelebration", "upsetWithCall" })
            { FieldInfo fc = cmT.GetField(f + "_Count", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public), fmin = cmT.GetField(f + "_Min", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public), fmax = cmT.GetField(f + "_Max", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public); sb.Append(f + "[" + (fc == null ? "?" : "" + fc.GetValue(null)) + ", " + (fmin == null ? "?" : "" + fmin.GetValue(null)) + ".." + (fmax == null ? "?" : "" + fmax.GetValue(null)) + "] "); }
            PaLog(sb.ToString());
            object anim = XGet(first, "anim"); if (anim == null) return;
            StringBuilder ps = new StringBuilder("animator parameters: ");
            Array pars = XGet(anim, "parameters") as Array; if (pars == null) { PaLog("animator has no parameter list"); return; }
            foreach (object pr in pars)
            {
                string nm = Convert.ToString(XGet(pr, "name")), ty = Convert.ToString(XGet(pr, "type")); string val = "";
                try { MethodInfo gm = anim.GetType().GetMethod(ty == "Int" ? "GetInteger" : ty == "Float" ? "GetFloat" : "GetBool", new[] { typeof(string) }); if (gm != null && ty != "Trigger") val = "=" + gm.Invoke(anim, new object[] { nm }); } catch { }
                if (nm.IndexOf("cel", StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf("emote", StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf("react", StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf("after", StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf("idle", StringComparison.OrdinalIgnoreCase) >= 0) ps.Append(nm + ":" + ty + val + ", ");
            }
            PaLog(ps.ToString());
            try
            {
                if (!celebClipsLogged)
                {
                    celebClipsLogged = true; object rc = XGet(anim, "runtimeAnimatorController"); Array cl = rc == null ? null : XGet(rc, "animationClips") as Array;
                    if (cl != null) { List<string> nm = new List<string>(); foreach (object c in cl) nm.Add(Convert.ToString(XGet(c, "name"))); PaLog("animator controller has " + nm.Count + " clips: " + string.Join(" | ", nm.ToArray())); }
                    object ctl = rc; PaLog("animator controller: " + (ctl == null ? "none" : ctl.GetType().Name + " '" + XGet(ctl, "name") + "', layers=" + XGet(anim, "layerCount")));
                }
                MethodInfo gs = anim.GetType().GetMethod("GetCurrentAnimatorStateInfo", new[] { typeof(int) });
                if (gs != null) { object si = gs.Invoke(anim, new object[] { 0 }); PaLog("animator state: hash=" + XGet(si, "shortNameHash") + " normalizedTime=" + XGet(si, "normalizedTime") + " length=" + XGet(si, "length") + " inTransition=" + anim.GetType().GetMethod("IsInTransition", new[] { typeof(int) }).Invoke(anim, new object[] { 0 })); }
            } catch (Exception ex) { PaLog("animator state diag failed: " + ex.Message); }
            try { MethodInfo ci = anim.GetType().GetMethod("GetCurrentAnimatorClipInfo", new[] { typeof(int) }); Array ca = ci == null ? null : ci.Invoke(anim, new object[] { 0 }) as Array; if (ca != null && ca.Length > 0) PaLog("animator current clip: " + XGet(XGet(ca.GetValue(0), "clip"), "name")); } catch { }
        }
        void CelebTest(string arg)
        {
            string[] w = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); if (w.Length == 0) { PaLog("celeb_test: say a category: None UpsetWithCall QBCelebration FirstDownCelebration DefensiveCelebration Frustrated Touchdown Generic"); return; }
            string cat = w[0], who = w.Length > 1 ? w[1].ToLowerInvariant() : "all", ev = w.Length > 2 ? string.Join(" ", w, 2, w.Length - 2) : CelebEventDefault(cat);
            int cnt = 0; foreach (object p in CelebPlayers())
            {
                object off = XGet(p, "onOffense"); bool o = off is bool && (bool)off; int num = -1; int.TryParse(Convert.ToString(XGet(p, "number")), out num);
                bool pick = who == "all" || (who == "offense" && o) || (who == "defense" && !o) || (who.StartsWith("#") && who.Substring(1) == num.ToString());
                if (!pick) continue;
                try { if (CelebSet(p, cat, ev)) { cnt++; celebTouched = true; } } catch (Exception ex) { PaLog("celeb_test: " + CelebName(p) + " failed: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); break; }
            }
            PaLog("celeb_test: " + cat + " event '" + ev + "' set on " + cnt + " players (" + who + ")");
            try { CelebDiag(who); } catch (Exception ex) { PaLog("celeb diag failed: " + ex.Message); }

            CelebLogState("after test");
        }

        // reads both rosters from the game so every player's name can be matched to a jersey number
        string paRosterFor = ""; bool paRosterResetBar;
        void PaRosterReset()
        {
            paRosterTried = false; paRosterTries = 0; paRosterAt = Time.realtimeSinceStartup + 4f; paRosterFor = ""; paExpectKick = true; paPrevTd = false; paPlaysSeen = 0; paSawSnap = false;
            paPlayers.Clear(); paNums.Clear(); paTeams[1] = null; paTeams[2] = null; paDepthLogged[1] = false; paDepthLogged[2] = false;
            for (int i = 0; i < paRetNum.Length; i++) paRetNum[i] = -1;
        }
        void PaRosterLoad()
        {
            paRosterTried = true; paPlayers.Clear(); paRosterFor = sbHomeAbbr + "/" + sbAwayAbbr;
            List<object> holders = new List<object>(); object mm = AnStatic("MatchManager", "instance"); if (mm != null) holders.Add(mm);
            foreach (string tn in new[] { "GameSetupManager", "PersistentData", "TeamSelectManager" })
            {
                object o = AnStatic(tn, "instance"); if (o == null) o = AnStatic(tn, "Instance"); if (o != null) holders.Add(o);
                Type t = FindTypeAny(tn); if (t != null) { try { foreach (UnityEngine.Object uo in Resources.FindObjectsOfTypeAll(t)) { Component cc = uo as Component; if (cc != null && cc.gameObject.scene.IsValid()) { holders.Add(uo); break; } } } catch { } }
            }
            object homeT = null, awayT = null; string where = "";
            Type[] statics = { FindTypeAny("GameSetupManager"), FindTypeAny("MatchManager"), FindTypeAny("PersistentData") };
            List<KeyValuePair<object, Type>> srcs = new List<KeyValuePair<object, Type>>();
            foreach (object h in holders) srcs.Add(new KeyValuePair<object, Type>(h, h.GetType()));
            foreach (Type st in statics) if (st != null) srcs.Add(new KeyValuePair<object, Type>(null, st));
            foreach (KeyValuePair<object, Type> kv in srcs)
            {
                foreach (FieldInfo f in kv.Value.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                {
                    if (f.FieldType.Name != "TeamData") continue; object v = null; try { v = f.IsStatic ? f.GetValue(null) : (kv.Key == null ? null : f.GetValue(kv.Key)); } catch { }
                    if (v == null) continue; string fn = f.Name.ToLowerInvariant();
                    if (fn.Contains("home") && homeT == null) { homeT = v; where += kv.Value.Name + "." + f.Name + " "; }
                    else if (fn.Contains("away") && awayT == null) { awayT = v; where += kv.Value.Name + "." + f.Name + " "; }
                }
            }
            if (homeT == null && awayT == null)
            {
                // fallback: any live object that holds a TeamData (the setup screen is gone during a match, but the lineup / stats windows keep one); sides are matched by the team abbreviation on the scoreboard
                int seen = 0; StringBuilder abbrs = new StringBuilder();
                try
                {
                    Dictionary<Type, FieldInfo[]> tdFields = new Dictionary<Type, FieldInfo[]>();
                    foreach (UnityEngine.Object uo in Resources.FindObjectsOfTypeAll(typeof(MonoBehaviour)))
                    {
                        Type t = uo.GetType(); FieldInfo[] tf;
                        if (!tdFields.TryGetValue(t, out tf))
                        {
                            List<FieldInfo> keep = new List<FieldInfo>();
                            if (!(t.Namespace != null && t.Namespace.StartsWith("Unity"))) foreach (FieldInfo f0 in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)) if (f0.FieldType.Name == "TeamData") keep.Add(f0);
                            tf = keep.ToArray(); tdFields[t] = tf;      // one reflection pass per TYPE, not per object (there are tens of thousands of objects)
                        }
                        if (tf.Length == 0) continue;
                        Component cc = uo as Component; if (cc == null || !cc.gameObject.scene.IsValid()) continue;
                        foreach (FieldInfo f in tf)
                        {
                            if (f.FieldType.Name != "TeamData") continue; object v = null; try { v = f.GetValue(uo); } catch { } if (v == null) continue;
                            seen++; string ab = ""; try { ab = XAbbr(v).ToUpperInvariant(); } catch { }
                            if (abbrs.Length < 300) abbrs.Append(t.Name + "." + f.Name + "=" + ab + " ");
                            if (ab.Length == 0) continue;
                            if (ab == sbHomeAbbr && homeT == null) { homeT = v; where += t.Name + "." + f.Name + " "; }
                            else if (ab == sbAwayAbbr && awayT == null) { awayT = v; where += t.Name + "." + f.Name + " "; }
                        }
                    }
                }
                catch (Exception ex) { PaLog("roster: scan failed: " + ex.Message); }
                if (homeT == null && awayT == null) PaLog("roster: scan saw " + seen + " team objects (" + abbrs + ") for home '" + sbHomeAbbr + "' away '" + sbAwayAbbr + "'");
            }
            if (homeT == null && awayT == null) { paRosterTries++; if (paRosterTries < 8) { paRosterTried = false; paRosterAt = Time.realtimeSinceStartup + 20f; } PaLog("roster: no team data found (try " + paRosterTries + ") on MatchManager / GameSetupManager (jersey numbers limited to the ones the play text shows) - run dump_type PlayerData,RosterData,TeamData"); return; }
            paTeams[1] = homeT; paTeams[2] = awayT; paDepthLogged[1] = paDepthLogged[2] = false; try { PaDepthReturner(1, false); PaDepthReturner(2, false); } catch (Exception ex) { PaLog("depth chart read failed: " + ex.Message); }
            int a = PaReadTeam(homeT, 1), b = PaReadTeam(awayT, 2);
            PaLog("roster: " + a + " home and " + b + " away players read from " + where.Trim() + (a + b == 0 ? " - no jersey numbers found, run dump_type PlayerData,RosterData" : ""));
        }
        int PaReadTeam(object team, int side)
        {
            if (team == null) return 0; object roster = XGet(team, "MainRoster"); if (roster == null) return 0;
            List<object> pl = new List<object>(); PaWalk(roster, 0, pl);
            int n = 0; bool logged = false;
            foreach (object p in pl)
            {
                string first = "", last = "", full = "", pos = ""; int num = -1; StringBuilder sample = new StringBuilder();
                foreach (MemberInfo mi in p.GetType().GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    object v = null; try { if (mi is FieldInfo) v = ((FieldInfo)mi).GetValue(p); else if (mi is PropertyInfo && ((PropertyInfo)mi).GetIndexParameters().Length == 0 && ((PropertyInfo)mi).CanRead) v = ((PropertyInfo)mi).GetValue(p, null); else continue; } catch { continue; }
                    if (v == null) continue; string nm = mi.Name.Replace("<", "").Replace(">k__BackingField", "").ToLowerInvariant();
                    if (!logged && (v is string || v is int || v.GetType().IsEnum)) sample.Append(mi.Name + "=" + v + "  ");
                    if (v is string) { if (nm == "firstname") first = (string)v; else if (nm == "lastname") last = (string)v; else if (nm == "fullname" || nm == "playername" || nm == "name" || nm == "displayname") full = (string)v; }
                    else if (v is int && (nm.Contains("jersey") || nm == "number" || nm == "playernumber" || nm == "uniformnumber") && num < 0) num = (int)v;
                    else if (v.GetType().IsEnum && nm.Contains("position")) pos = v.ToString();
                    else if (v is string && nm.Contains("position")) pos = (string)v;
                }
                if (!logged) { logged = true; PaLog("roster sample: " + sample); StringBuilder mm2 = new StringBuilder(); foreach (MemberInfo m2 in p.GetType().GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)) if (m2 is FieldInfo || m2 is PropertyInfo) mm2.Append(m2.Name + ", "); PaLog("roster members: " + mm2); }
                string name = full.Length > 0 ? full : (first + " " + last).Trim(); if (name.Length == 0 || num < 0) continue;
                name = name.ToUpperInvariant(); paNums[name] = num; paPlayers.Add(new PaPl { name = name, num = num, pos = pos, side = side }); n++;
            }
            return n;
        }
        static void PaWalk(object o, int depth, List<object> found)
        {
            if (o == null || depth > 3 || found.Count > 400) return;
            if (o is string) return;
            System.Collections.IDictionary dic = o as System.Collections.IDictionary;
            System.Collections.IEnumerable en = dic != null ? (System.Collections.IEnumerable)dic.Values : o as System.Collections.IEnumerable;
            if (en != null) { int k = 0; foreach (object x in en) { if (x == null) continue; if (++k > 300) break; string tn = x.GetType().Name; if (tn.StartsWith("PlayerData")) found.Add(x); else PaWalk(x, depth + 1, found); } return; }
            if (o.GetType().IsPrimitive || o.GetType().IsEnum) return;
            if (o.GetType().Name.StartsWith("PlayerData")) { found.Add(o); return; }
            foreach (FieldInfo f in o.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)) { object v = null; try { v = f.GetValue(o); } catch { } if (v != null && !(v is string) && !f.FieldType.IsPrimitive) PaWalk(v, depth + 1, found); }
        }

        // ---- td_delay: in spectate mode the game picks the next plays by itself right after a score; that call is held back for td_delay seconds ----
        static float tdDelay = 6f; static string tdHook = "PickPlaysForAI_SpectateMode"; static string tdMsg; static bool tdInstalled, tdBypass, tdLatch; static float tdUntil; static MethodBase tdPendM; static object tdPendI;
        static bool TdDelay_Pre(object __instance, MethodBase __originalMethod)
        {
            try
            {
                if (tdBypass || tdDelay <= 0f) return true;
                // v1.29.87: a two-point try holds the next play too, good or failed (recognised from the play text; the game does not flag it as a touchdown)
                bool tdTwo = MusFlag("IsRunningPAT") && Time.realtimeSinceStartup - tdTwoAt < 30f;
                if (!MusFlag("PET_IsTouchdown") && !tdTwo) { tdLatch = false; if (MusFlag("IsRunningPAT") && !tdLatch && tdLogPat++ < 12) tdMsg = "td_delay: not held - extra point (or the two-point result was not read in time)"; return true; }
                if (tdLatch) return true;
                tdLatch = true; tdUntil = Time.realtimeSinceStartup + tdDelay; tdPendM = __originalMethod; tdPendI = __instance;
                tdMsg = "td_delay: next play held for " + tdDelay.ToString("0.#") + " s after the " + (tdTwo && !MusFlag("PET_IsTouchdown") ? "two-point try" : "touchdown"); return false;
            }
            catch { return true; }
        }
        // ---- celebrations end when the next play is set up: everyone still celebrating (ring, the game's own frustrated reactions) stops, goes to his huddle spot and breaks from the huddle as usual ----
        static ScoreBug selfInst; // v1.29.89: Axis Mod Core's commentary logs "kick clip: ANNOUNCERAUDIO/ACTIVE_PLAY_DESCRIPTION/PUNT_OOB" when a punt goes out of bounds - the game's play text says nothing about it, so this log line is how a punt out of bounds is told from a downed one
        static long paOobTicks; static bool sbTapOn, paPuntPlainAt = true;
        class SbLogTap : BepInEx.Logging.ILogListener
        {
            public void LogEvent(object sender, BepInEx.Logging.LogEventArgs e)
            {
                try { string d = e.Data as string; if (d == null && e.Data != null) d = e.Data.ToString(); if (d != null && d.IndexOf("ACTIVE_PLAY_DESCRIPTION/PUNT_OOB", StringComparison.Ordinal) >= 0) paOobTicks = DateTime.UtcNow.Ticks; } catch { }
            }
            public void Dispose() { }
        }
        static float tdTwoAt = -100f; static int tdLogPat; static bool npInstalled, npEnd = true, npPut = false; static int npLogs;
        static void NextPlay_Pre()
        {
            try { if (selfInst != null && npEnd) selfInst.EndCelebrationsNow(); } catch (Exception ex) { if (npLogs++ < 3) selfInst.PaLog("celebration end failed: " + ex.Message); }
        }
        void EndCelebrationsNow()
        {
            if (celebRunners.Count == 0 && (celebScorerR == null || celebScorerR.done) && celebForcedList.Count == 0) return;
            List<object> all = new List<object>(); int n = 0;
            foreach (CelebRunner r in celebRunners) { if (!r.done) all.Add(r.p); }
            if (celebScorerR != null && !celebScorerR.done) all.Add(celebScorerR.p);
            foreach (object p in celebForcedList) if (!all.Contains(p)) all.Add(p);
            foreach (CelebRunner r in celebRunners) { try { SlotRestore(r); } catch { } }
            try { CelebGatherStop(); } catch { }   // gives every runner his AI, physics and slot back
            foreach (object p in all)
            {
                try { CelebReleaseOne(p); if (npPut) XCall(p, "PutPlayerInHuddlePosition"); n++; } catch { }
            }
            celebForced = false; celebForcedList.Clear(); celebScorerSeen = false;
            if (celebLog) PaLog("celebration: the next play is being set up - " + n + " players stop celebrating and go back to their huddle spots");
        }
        void TdDelayTick()
        {
            if (!npInstalled) { npInstalled = true; try { Type t = FindTypeAny("PlayManager"); MethodInfo m = null; if (t != null) foreach (MethodInfo mi in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)) if (mi.Name == "SetupPlay") { m = mi; break; } MethodInfo pre = typeof(ScoreBug).GetMethod("NextPlay_Pre", BindingFlags.NonPublic | BindingFlags.Static); if (m != null && pre != null) { new HarmonyLib.Harmony("hazen.mymod.scorebug.nextplay").Patch(m, new HarmonyLib.HarmonyMethod(pre), null); PaLog("celebration: will end when the next play is set up (hooked PlayManager.SetupPlay)"); } else PaLog("celebration: PlayManager.SetupPlay not found - celebrations end on their own"); } catch (Exception ex) { PaLog("nextplay hook failed: " + ex.Message); } }
            if (!tdInstalled) { tdInstalled = true; try { Type t = FindTypeAny("PlayManager"); MethodInfo m = t == null ? null : t.GetMethod(tdHook, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null); MethodInfo pre = typeof(ScoreBug).GetMethod("TdDelay_Pre", BindingFlags.NonPublic | BindingFlags.Static); if (m != null && pre != null) { new HarmonyLib.Harmony("hazen.mymod.scorebug.tddelay").Patch(m, new HarmonyLib.HarmonyMethod(pre), null); PaLog("td_delay: hooked PlayManager." + tdHook); } else PaLog("td_delay: PlayManager." + tdHook + " not found - no delay"); } catch (Exception ex) { PaLog("td_delay hook failed: " + ex.Message); } }
            if (tdMsg != null) { string mm = tdMsg; tdMsg = null; PaLog(mm); }
            if (tdPendM != null && Time.realtimeSinceStartup >= tdUntil)   // (anyone still celebrating when the next play is set up is stopped cleanly: see EndCelebrationsNow)
            {
                MethodBase m = tdPendM; object i = tdPendI; tdPendM = null; tdPendI = null; tdBypass = true;
                try { m.Invoke(i, null); PaLog("td_delay: next play released"); } catch (Exception ex) { PaLog("td_delay release failed: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); }
                tdBypass = false;
            }
        }
        void PaPoll()
        {
            float now = Time.realtimeSinceStartup;
            if (!sbTapOn) { sbTapOn = true; try { BepInEx.Logging.Logger.Listeners.Add(new SbLogTap()); PaLog("punt out of bounds: listening for the commentary's PUNT_OOB line"); } catch (Exception ex) { PaLog("log listener failed: " + ex.Message); } }
            try { PerfT("PaPoll>TdDelayTick", delegate { TdDelayTick(); }); } catch { }
            if (paTestPending.Length > 0) { string tp = paTestPending; paTestPending = ""; try { PaTest(tp); } catch (Exception ex) { PaLog("test failed: " + ex.Message); } }
            if (!paOn || !refOn || !refInMatch) { paPend = false; return; }
            if (!sfxOn) { if (paOnceWarn.Length == 0) { paOnceWarn = "x"; PaLog("the announcer needs sfx 1 (it shares the sound effects' play tracking) - it stays quiet while sfx is 0"); } return; }
            bool act = MusFlag("IsPlayActive");
            if (act && !paPrevAct) { paPlaysSeen++; paSawSnap = true; if (npEnd) { try { EndCelebrationsNow(); } catch { } }   /* safety: whatever is still celebrating stops at the snap / kickoff */ paSnapAt = now; paPend = false; paCap = false; try { CelebSnapshot(); } catch { } }
            string qn = sbSc == null ? "" : SbTxtOf(XGet(sbSc, "quarter_Txt") as Component).Trim(); if (qn != paQtrSeen) { if (paQtrSeen.Length > 0 && qn.StartsWith("3")) { paExpectKick = true; paHalfKick = true; paPlaysSeen = 0; } paQtrSeen = qn; }
            if (!act && paPrevAct) { if (!paSawSnap) PaLog("play end ignored: no snap has been seen yet in this match (the game's old play flag was still set from the last game)"); else { paEndAt = now; paPend = true; paCap = false; paExpectKick = false; } }
            paPrevAct = act;
            // the game is about to announce the next play: set it up (down, distance, ball spot) once the call for the last play has been made
            if (paPrePend && paSetupOn)
            {
                if (paPend && now - paPreAt < paWait + 1.5f) { }
                else { paPrePend = false; paChosenDone = false; paChosenLogged = false; paChosenUntil = Math.Max(paChosenUntil, now + 12f); try { PerfT("PaPoll>Setup", delegate { PaSetupFromGame(); }); } catch (Exception ex) { PaLog("setup failed: " + ex.Message); } }
            }
            else if (paPrePend) { paPrePend = false; paChosenDone = false; paChosenLogged = false; paChosenUntil = Math.Max(paChosenUntil, now + 12f); }
            // the next play is chosen: kickoff / punt formation calls
            if (act && paHurry && now >= paHurrySampleAt) { paHurrySampleAt = now + 0.25f; try { object pm = AnStatic("PlayManager", "instance"); object hv = pm == null ? null : XGet(pm, "isOffenseInHurryUpMode"); if (hv is bool && (bool)hv) paHurryNow = true; } catch { } }
            try { PerfT("PaPoll>ScoreSetTick", delegate { ScoreSetTick(); }); } catch (Exception ex) { PaLog("set_score failed: " + ex.Message); }
            try   // v1.29.91: the huddle breaks (the next play - PAT, two-point try, kickoff, scrimmage - has been chosen): every touchdown / turnover celebration ends right then, the gather ring included
            {
                bool over = MusFlag("IsPlayOver");
                if (celebHuddleStop && celebPrevOver && !over && !act && (celebTouched || celebForcedList.Count > 0 || celebRunners.Count > 0 || celebScorerR != null))
                { PaLog("celebration: huddle broke for the next play - all celebrations stopped (" + celebRunners.Count + " gathering, " + celebForcedList.Count + " forced)"); bool cpp = celebPerPlayer; CelebGatherStop(); celebPerPlayer = false; try { CelebRelease(); } finally { celebPerPlayer = cpp; } CelebReset(); }
                celebPrevOver = over;
            }
            catch { }
            if (celebTurnAt > 0f) PerfT("PaPoll>CelebTurnTick", delegate { CelebTurnTick(now); });
            if (catchTrackOn) { try { PerfT("PaPoll>CatchTrackTick", delegate { CatchTrackTick(now, act); }); } catch { catchTrackOn = false; } }
            if (paCatchProbe && act)
            {
                try
                {
                    object pm2 = AnStatic("PlayManager", "instance"); object ct = pm2 == null ? null : XGet(pm2, "catchOccurredTimer"); float cv = ct is float ? (float)ct : 0f;
                    if (cv > 0f && paCatchPrev <= 0f) { object mm2 = AnStatic("MatchManager", "instance"); PaLog("catch probe: catchOccurredTimer " + cv.ToString("F2", CultureInfo.InvariantCulture) + ", ballOn " + (mm2 == null ? "?" : PfdF(XGet(mm2, "ballOn")).ToString("F2", CultureInfo.InvariantCulture)) + ", ballWasThrown " + (pm2 == null ? "?" : Convert.ToString(XGet(pm2, "ballWasThrown"))) + ", offense " + paOff); }
                    paCatchPrev = cv;
                }
                catch { }
            }
            bool gap = MusFlag("IsPlayOver") && !act;
            if (paPrevGap && !gap && !act) { paChosenUntil = now + 4f; paChosenDone = false; paChosenLogged = false; if (paSetupDefer) paDeferEval = now + 0.8f; }
            paPrevGap = gap;
            if (!paChosenDone && (now < paChosenUntil || (act && !paPrevActChosen)))
            {
                try { PerfT("PaPoll>ChosenPoll", delegate { PaChosenPoll(now, act); }); } catch (Exception ex) { paChosenDone = true; PaLog("formation call failed: " + ex.Message); }
            }
            paPrevActChosen = act;
            if (refInMatch && !paWasIn) { paWasIn = true; paRosterTries = 0; paRosterTried = false; paRosterAt = now + 4f; paExpectKick = true; paPrevTd = false; paPlaysSeen = 0; paSawSnap = false; }
            if (!refInMatch) paWasIn = false;
            // a new game in the same session (different teams / players): forget the old rosters, depth charts and learned returners so the numbers are read again
            {
                string cur = sbHomeAbbr + "/" + sbAwayAbbr; bool noBar = sbSc == null;
                if (paRosterTried && (noBar || (paRosterFor.Length > 0 && sbHomeAbbr.Length > 0 && sbAwayAbbr.Length > 0 && cur != paRosterFor)))
                { if (!(noBar && paRosterResetBar)) PaLog("roster: " + (noBar ? "the match ended" : "teams changed (" + paRosterFor + " -> " + cur + ")") + " - rosters will be read again"); paRosterResetBar = noBar; PaRosterReset(); }
                if (!noBar) paRosterResetBar = false;
            }
            if (!paRosterTried && now >= paRosterAt) { try { PerfT("PaPoll>RosterLoad", delegate { PaRosterLoad(); }); } catch (Exception ex) { PaLog("roster: failed: " + ex.Message); } }
            try { PerfT("PaPoll>CelebReleaseCheck", delegate { CelebReleaseCheck(); }); } catch { }
            try { PerfT("PaPoll>SidelineTick", delegate { SidelineTick(); }); } catch { }
            try { PerfT("PaPoll>CelebRelGuardTick", delegate { CelebRelGuardTick(); }); } catch { }
            try { PerfT("PaPoll>CelebSpeedCalTick", delegate { CelebSpeedCalTick(); }); } catch { }
            if (celebGatherTest.Length > 0) { string gt = celebGatherTest == "auto" ? "" : celebGatherTest; celebGatherTest = ""; try { CelebGatherTest(gt); } catch (Exception ex) { PaLog("celeb_gather_test failed: " + ex.Message); } }
            if (celebTestPending.Length > 0) { string ct = celebTestPending; celebTestPending = ""; try { CelebTest(ct); } catch (Exception ex) { PaLog("celeb_test failed: " + ex.Message); } }
            if (celebStateAt > 0f && now >= celebStateAt) { celebStateAt = 0f; try { PerfT("PaPoll>CelebLogState", delegate { CelebLogState("0.8 s after the play"); }); } catch { } }
            if (celebState2At > 0f && now >= celebState2At) { celebState2At = 0f; try { PerfT("PaPoll>CelebLogState", delegate { CelebLogState("3 s after the play"); }); } catch { } }
            if (!paPend) return;
            if (!paCap)
            {
                if (now < paEndAt + 0.2f) return;
                paCap = true; paOff = sfxOffAtSnap; paTd = MusFlag("PET_IsTouchdown"); paInc = MusFlag("PET_IsIncomplete"); paMadeFG = MusFlag("PET_IsMadeFG");
                paSafety = MusFlag("IsSafety"); paSack = sfxSackLatch || SfxSacked(); paTurn = sfxTurnLatch || MusFlag("IsTurnover"); paFg = sfxFgLatch; paSt = sfxStLatch; paPass = sfxPassLatch; paDd = sfxDdAtSnap; paPenCap = MusPenOnPlay();
                if (celebOn) { try { PerfT("PaPoll>CelebFromFlags", delegate { CelebFromFlags(); }); } catch (Exception ex) { PaLog("celebration failed: " + ex.Message); } }
                celebStateAt = now + 0.8f; celebState2At = now + 3f;
            }
            string txt = sfxPlayText;
            bool have = sfxPlayTextAt >= paSnapAt && txt.Length > 0 && PaTextKey(txt) != paLastKey;
            if (have) PerfT("PaPoll>PaFire", delegate { PaFire(txt, false); });
            else if (now - paEndAt >= paWait) PerfT("PaPoll>PaFire", delegate { PaFire("", true); });
        }

        void AnAuditionPoll()
        {
            float now = Time.realtimeSinceStartup;
            if (anTestPending && refInMatch)
            {
                anTestPending = false; anAuditList.Clear();
                foreach (string f0 in anTestArg.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries)) { string f = f0.Trim(); if (f.Length == 0 || f == "1" || f.ToLowerInvariant() == "yards") f = "beforePlay_DND_YardsToGo"; anAuditList.Add(f); }
                if (anAuditList.Count == 0) anAuditList.Add("beforePlay_DND_YardsToGo");
                anAuditGrp = 0; anAuditIdx = 1; anAuditNext = 0f;
                Logger.LogInfo("SCOREBUG announcer audition: " + string.Join(", ", anAuditList.ToArray()) + " (one clip every ~2 seconds)");
            }
            if (anAuditIdx <= 0 || now < anAuditNext) return;
            object am = AnStatic("AudioManager", "self"), ann = XGet(XGet(am, "commentary"), "announcer");
            if (am == null || ann == null) { Logger.LogWarning("SCOREBUG announcer audition: announcer audio not ready (play one down first)"); anAuditIdx = 0; return; }
            if (anAuditGrp >= anAuditList.Count) { anAuditIdx = 0; Logger.LogInfo("SCOREBUG announcer audition: done"); return; }
            string gname = anAuditList[anAuditGrp]; object grp = XGet(ann, gname);
            if (grp == null) { Logger.LogWarning("SCOREBUG announcer audition: no group named '" + gname + "'"); anAuditGrp++; anAuditIdx = 1; return; }
            int count = (int)Math.Round(PfdF(XGet(grp, "count")));
            if (anAuditIdx > count) { anAuditGrp++; anAuditIdx = 1; anAuditNext = now + 1.5f; return; }
            MethodInfo gm = null; foreach (MethodInfo mm in am.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)) if (mm.Name == "GetAudioClip" && mm.GetParameters().Length == 2) { gm = mm; break; }
            if (gm == null) { anAuditIdx = 0; return; }
            object clip; anBypass = true; try { clip = gm.Invoke(am, new object[] { grp, anAuditIdx }); } finally { anBypass = false; }
            if (refTAS == null) refTAS = FindType("UnityEngine.AudioSource");
            if (refTAC == null) refTAC = FindType("UnityEngine.AudioClip");
            if (anAudSrc == null) { GameObject go = new GameObject("SB_Audition"); anAudSrc = go.AddComponent(refTAS); PropertyInfo sb = refTAS.GetProperty("spatialBlend"); if (sb != null) sb.SetValue(anAudSrc, 0f, null); }
            float len = 1.5f;
            if (clip != null)
            {
                refTAS.GetMethod("PlayOneShot", new Type[] { refTAC, typeof(float) }).Invoke(anAudSrc, new object[] { clip, 1f });
                PropertyInfo lp = refTAC.GetProperty("length"); if (lp != null) len = Convert.ToSingle(lp.GetValue(clip, null));
            }
            UnityEngine.Object uo = clip as UnityEngine.Object;
            Logger.LogInfo("SCOREBUG announcer audition: " + gname + " clip " + anAuditIdx + "/" + count + " = file '" + (uo == null ? "null" : uo.name) + "' (" + len.ToString("F1", CultureInfo.InvariantCulture) + " s)");
            anAuditIdx++; anAuditNext = now + len + 1.2f;
        }
        static bool anClipsDone;
        static bool paPrePend; static float paPreAt;
        static void AnDiag_Pre(object __instance)
        {
            paPrePend = true; paPreAt = Time.realtimeSinceStartup;      // the game is about to announce the next play (down and distance): the PA sets the play up at the same moment
            try
            {
                if (!anClipsDone && __instance != null && sLog != null)
                {
                    anClipsDone = true;
                    foreach (string fld in new[] { "beforePlay_DND_YardsToGo" })
                    {
                        System.Collections.IEnumerable arr = XGet(__instance, fld) as System.Collections.IEnumerable; if (arr == null) { sLog.LogInfo("SCOREBUG announcer clips: " + fld + " not readable"); continue; }
                        StringBuilder cb = new StringBuilder(); int ci = 0;
                        foreach (object c in arr) { UnityEngine.Object uo = c as UnityEngine.Object; cb.Append(ci++ + "=" + (uo == null ? "null" : uo.name) + "  "); }
                        sLog.LogInfo("SCOREBUG announcer clips " + fld + " (index=name): " + cb.ToString());
                    }
                }
                if (anLogged > 400 || sLog == null) return; anLogged++;
                object mm = AnStatic("MatchManager", "instance"); if (mm == null) return;
                float ball = PfdF(XGet(mm, "ballOn")), fd = PfdF(XGet(mm, "firstDown")), sav = PfdF(XGet(mm, "savedLineOfScrim"));
                object down = XGet(mm, "Down");
                Type ft = FindTypeAny("FieldManager"); int num = -1;
                MethodInfo fdiff = ft == null ? null : ft.GetMethod("FindDifference", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo conv = ft == null ? null : ft.GetMethod("ConvertDistanceToYards", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (fdiff != null && conv != null) { object d = fdiff.Invoke(null, new object[] { fd, ball }); object y = conv.Invoke(null, new object[] { d }); num = (int)Math.Round(PfdF(y)); }
                object bp = XGet(mm, "beforePlay"); float bpLine = bp == null ? -1f : PfdF(XGet(bp, "YardLine")); object bpDown = bp == null ? null : XGet(bp, "Down");
                object pm = PfdPenMgr(); object onPlay = pm == null ? null : (pm.GetType().GetMethod("IsPenaltyOnPlay", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null) != null ? pm.GetType().GetMethod("IsPenaltyOnPlay", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null).Invoke(pm, null) : null);
                object acc = pm == null ? null : XGet(pm, "isPenaltyAccepted");
                string board = anScore == null ? "?" : SbT(anScore, "downAndDistance_Txt");
                sLog.LogInfo("SCOREBUG announcer: down=" + down + " ballOn=" + ball.ToString("F2", CultureInfo.InvariantCulture) + " firstDown=" + fd.ToString("F2", CultureInfo.InvariantCulture) + " -> announcer distance=" + num
                    + " | savedLOS=" + sav.ToString("F2", CultureInfo.InvariantCulture) + " beforePlay(line=" + bpLine.ToString("F2", CultureInfo.InvariantCulture) + " down=" + bpDown + ") | penaltyOnPlay=" + onPlay + " accepted=" + acc + " | scoreboard='" + board + "'");
            }
            catch (Exception e) { if (sLog != null && anLogged < 3) sLog.LogWarning("SCOREBUG announcer diag failed: " + e.Message); }
        }

        // ---------------------------------------------------------------- kick floors (v1.16.0)
        // KickMeterManager: power = meter fill * 100 (GetKickPower); height angle = kickAngle in degrees, clamped to kickAngleMin..kickAngleMax (20..60).
        static float kmPowFloor = 0f, kmAngFloor = 0f, kmOrigMin = float.NaN;
        void HookKick()
        {
            Type kt = FindTypeAny("KickMeterManager"); if (kt == null) { Logger.LogWarning("SCOREBUG kick floor: KickMeterManager not found"); return; }
            string r = "";
            foreach (string[] pr in new string[][] { new[] { "GetKickPower", "KmPower_Post" }, new[] { "GetKickHeightAngle", "KmPower_Post" }, new[] { "UpdateKickAngle", "KmAngle_Post" }, new[] { "ShowWindow", "KmAngle_Post" }, new[] { "MoveKickArrow_UpDown", "KmAngle_Post" } })
            {
                MethodInfo m = null; foreach (MethodInfo mm in kt.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)) if (mm.Name == pr[0]) { m = mm; break; }
                MethodInfo post = typeof(ScoreBug).GetMethod(pr[0] == "GetKickHeightAngle" ? "KmHeight_Post" : pr[1], BindingFlags.NonPublic | BindingFlags.Static);
                if (m == null || post == null) { r += "(missing " + pr[0] + ") "; continue; }
                new HarmonyLib.Harmony("hazen.mymod.scorebug.kick." + pr[0]).Patch(m, null, new HarmonyLib.HarmonyMethod(post)); r += pr[0] + " ";
            }
            Logger.LogInfo("SCOREBUG kick floor: hooked " + r);
        }
        // AxisModCore's onside kick (OnsideFeature.Onside) caps the meter on purpose, so the floors must not touch it
        // "is this an onside kick?" the way AxisModCore itself decides (OnsideFeature.Check): its Active flag, or on a kickoff the saved offensive play having an onside name.
        // OnsideFeature.Onside alone is not enough - it is only set later, after the meter window has already opened.
        static bool kmOnsideInit; static Type kmOnT; static PropertyInfo kmOnsideP; static MemberInfo kmActiveM; static MethodInfo kmIsOnsideName;
        static int kmOnFrame = -1; static bool kmOnVal;
        static bool KmOnside()
        {
            try
            {
                if (kmOnFrame == Time.frameCount) return kmOnVal;
                kmOnFrame = Time.frameCount; kmOnVal = false;
                if (!kmOnsideInit)
                {
                    kmOnT = FindTypeAny("OnsideFeature"); if (kmOnT == null) return false;      // not loaded (yet): retried after the miss timer
                    BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                    kmOnsideP = kmOnT.GetProperty("Onside", bf);
                    kmActiveM = (MemberInfo)kmOnT.GetField("Active", bf) ?? kmOnT.GetProperty("Active", bf);
                    foreach (MethodInfo m in kmOnT.GetMethods(bf)) if (m.Name == "IsOnsideName" && m.GetParameters().Length == 1) { kmIsOnsideName = m; break; }
                    kmOnsideInit = true;
                }
                object v = kmOnsideP != null ? kmOnsideP.GetValue(null, null) : null;
                if (v is bool && (bool)v) return kmOnVal = true;
                if (kmActiveM != null) { v = kmActiveM is FieldInfo ? ((FieldInfo)kmActiveM).GetValue(null) : ((PropertyInfo)kmActiveM).GetValue(null, null); if (v is bool && (bool)v) return kmOnVal = true; }
                if (kmIsOnsideName != null && RefGameFlag("IsKickoff"))
                {
                    object pm = AnStatic("PlayManager", "instance");
                    MethodInfo gs = pm == null ? null : pm.GetType().GetMethod("GetSavedOffensivePlay", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null);
                    object play = gs == null ? null : gs.Invoke(pm, null);
                    if (play != null) { v = kmIsOnsideName.Invoke(null, new object[] { play }); if (v is bool && (bool)v) return kmOnVal = true; }
                }
            }
            catch { }
            return kmOnVal;
        }
        static void KmPower_Post(ref float __result) { if (kmPowFloor > 0f && __result < kmPowFloor && !KmOnside()) __result = kmPowFloor; }
        static void KmHeight_Post(ref float __result) { if (kmAngFloor > 0f && __result < kmAngFloor && !KmOnside()) __result = kmAngFloor; }
        // only ever touches the meter while a floor is really in force, and puts back exactly what it changed - AxisModCore (OnsideFeature.KickMeter_Postfix)
        // changes the same meter object for onside kicks, so with the floor off or an onside kick selected this does nothing at all
        static bool kmTouched; static float kmSavedMin;
        static void KmAngle_Post(object __instance)
        {
            try
            {
                bool active = kmAngFloor > 0f && !KmOnside();
                if (!active)
                {
                    if (kmTouched) { XSet(__instance, "kickAngleMin", kmSavedMin); kmTouched = false; }
                    return;
                }
                float cur = PfdF(XGet(__instance, "kickAngleMin")), mx = PfdF(XGet(__instance, "kickAngleMax"));
                float want = Mathf.Min(Mathf.Max(kmAngFloor, kmTouched ? kmSavedMin : cur), mx);
                if (!kmTouched) { kmSavedMin = cur; kmTouched = true; }
                if (Math.Abs(cur - want) > 0.001f) XSet(__instance, "kickAngleMin", want);
                if (PfdF(XGet(__instance, "kickAngle")) < want) XSet(__instance, "kickAngle", want);
            }
            catch { }
        }

        // ---------------------------------------------------------------- penalty first-down fix (v1.15.0)
        // The game only gives a new first down after a penalty when the ball ends STRICTLY past the line to gain; landing exactly on it
        // produced "1st & IN". Two patches: the Accept button text (MatchManager.GetAcceptPenaltyDownAndDistance) and the real state
        // (MatchManager.ApplyPenalty -> FieldManager.SetFirstDownAndFirstDownLine, the game's own new-first-down routine).
        static bool pfdFix = true;
        static BepInEx.Logging.ManualLogSource sLog;
        static float pfdBallBefore, pfdFdBefore; static bool pfdHave;
        void HookPenFix()
        {
            sLog = Logger;
            Type mt = FindTypeAny("MatchManager"); if (mt == null) { Logger.LogWarning("SCOREBUG penalty fix: MatchManager not found"); return; }
            MethodInfo ap = mt.GetMethod("ApplyPenalty", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null);
            MethodInfo tx = null; foreach (MethodInfo m in mt.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)) if (m.Name == "GetAcceptPenaltyDownAndDistance") tx = m;
            MethodInfo pre = typeof(ScoreBug).GetMethod("PenApply_Pre", BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo post = typeof(ScoreBug).GetMethod("PenApply_Post", BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo tpost = typeof(ScoreBug).GetMethod("PenText_Post", BindingFlags.NonPublic | BindingFlags.Static);
            string r = "";
            if (ap != null) { new HarmonyLib.Harmony("hazen.mymod.scorebug.pfd1").Patch(ap, new HarmonyLib.HarmonyMethod(pre), new HarmonyLib.HarmonyMethod(post)); r += "ApplyPenalty "; }
            if (tx != null) { new HarmonyLib.Harmony("hazen.mymod.scorebug.pfd2").Patch(tx, null, new HarmonyLib.HarmonyMethod(tpost)); r += "GetAcceptPenaltyDownAndDistance "; }
            Logger.LogInfo("SCOREBUG penalty fix: hooked " + (r.Length > 0 ? r : "nothing"));
            // referee part 2 the moment the decision is made: ApplyPenalty = accepted; a *Decline* method = declined
            string dr = "";
            // accept: GUI_Penalties.AcceptPenalty() - called for the user's click AND by the AI (DecideForAI waits 2.5 s then calls it)
            Type gpt = FindTypeAny("GUI_Penalties");
            MethodInfo acc = gpt == null ? null : gpt.GetMethod("AcceptPenalty", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null);
            if (acc != null) { new HarmonyLib.Harmony("hazen.mymod.scorebug.refacc").Patch(acc, null, new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("RefAccept_Post", BindingFlags.NonPublic | BindingFlags.Static))); dr += "GUI_Penalties.AcceptPenalty(accept) "; }
            string[] decTypes = { "GUI_Penalties", "PenaltyManager", "MatchManager" };
            foreach (string dt in decTypes)
            {
                Type t = FindTypeAny(dt); if (t == null) continue;
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (m.Name.IndexOf("Decline", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    Logger.LogInfo("SCOREBUG referee: found " + dt + "." + m.Name + "(" + m.GetParameters().Length + " args)");
                    if (m.Name == "DeclinePenalty" || m.Name == "OnDeclinePenalty" || m.Name == "DeclinePenaltyButton")
                    { try { new HarmonyLib.Harmony("hazen.mymod.scorebug.refdec." + dt).Patch(m, null, new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("RefDecline_Post", BindingFlags.NonPublic | BindingFlags.Static))); dr += dt + "." + m.Name + "(decline) "; } catch (Exception e) { Logger.LogWarning("SCOREBUG referee: hook " + m.Name + " failed: " + e.Message); } }
                }
            }
            Logger.LogInfo("SCOREBUG referee: decision hooks: " + (dr.Length > 0 ? dr : "none"));
        }
        static float PfdF(object v) { try { return Convert.ToSingle(v, CultureInfo.InvariantCulture); } catch { return 0f; } }
        static float PfdYard()
        {
            try
            {
                Type ft = FindTypeAny("FieldManager"); if (ft == null) return 1f;
                FieldInfo f = ft.GetField("ONE_YARD", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (f != null) { float y = PfdF(f.GetValue(null)); if (y > 0.0001f) return y; }
            }
            catch { }
            return 1f;
        }
        static float pfdYardsPen; static bool pfdLogDir;
        static object PfdPenMgr()
        {
            Type pt = FindTypeAny("PenaltyManager"); if (pt == null) return null;
            FieldInfo fi = pt.GetField("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); if (fi != null) return fi.GetValue(null);
            PropertyInfo pi = pt.GetProperty("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); return pi == null ? null : pi.GetValue(null, null);
        }
        static float PfdDir(object mm)
        {
            try
            {
                Type g = FindTypeAny("Game");
                if (g != null)
                {
                    FieldInfo f = g.GetField("OffensiveFieldDirection", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); if (f != null) return Math.Sign(PfdF(f.GetValue(null)));
                    PropertyInfo pr = g.GetProperty("OffensiveFieldDirection", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); if (pr != null) return Math.Sign(PfdF(pr.GetValue(null, null)));
                }
                object v = XGet(mm, "OffensiveFieldDirection"); if (v != null) return Math.Sign(PfdF(v));
            }
            catch { }
            return 0f;
        }
        static void PenApply_Pre(object __instance)
        {
            pfdHave = false; pfdYardsPen = 0f;
            try
            {
                if (!pfdFix) return;
                object pm = PfdPenMgr(); object pen = pm == null ? null : pm.GetType().GetMethod("GetPenaltyOnPlay", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null).Invoke(pm, null);
                if (pen != null) pfdYardsPen = PfdF(pen.GetType().GetMethod("GetPenaltyYards", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null).Invoke(pen, null));
                pfdHave = true;
            }
            catch { }
        }
        static void PenApply_Post(object __instance)
        {
            try
            {
                if (!pfdFix || !pfdHave) return; pfdHave = false;
                if (pfdYardsPen <= 0f) return;                          // offensive penalty (ball goes backward): never a new first down
                object rp = XGet(__instance, "runningPat"); if (rp is bool && (bool)rp) return;
                float dir = PfdDir(__instance);
                if (dir == 0f) { if (!pfdLogDir) { pfdLogDir = true; if (sLog != null) sLog.LogWarning("SCOREBUG penalty fix: cannot read Game.OffensiveFieldDirection"); } return; }
                float after = PfdF(XGet(__instance, "ballOn")), fd = PfdF(XGet(__instance, "firstDown"));
                float tol = 0.02f * PfdYard();
                if (dir * (after - fd) < -tol) return;                  // still short of the line to gain
                // on or past the line to gain -> the game's own "new first down" routine
                Type ft = FindTypeAny("FieldManager"); object fm = null;
                foreach (FieldInfo f in __instance.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)) if (f.FieldType == ft) { fm = f.GetValue(__instance); if (fm != null) break; }
                if (fm == null && ft != null) { MethodInfo fo = typeof(UnityEngine.Object).GetMethod("FindFirstObjectByType", new Type[] { typeof(Type) }); if (fo == null) fo = typeof(UnityEngine.Object).GetMethod("FindObjectOfType", new Type[] { typeof(Type) }); if (fo != null) fm = fo.Invoke(null, new object[] { ft }); }
                MethodInfo sm = fm == null ? null : fm.GetType().GetMethod("SetFirstDownAndFirstDownLine", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null);
                if (sm == null) { if (sLog != null) sLog.LogWarning("SCOREBUG penalty fix: SetFirstDownAndFirstDownLine not reachable"); return; }
                sm.Invoke(fm, null);
                if (sLog != null) sLog.LogInfo("SCOREBUG penalty fix: defensive penalty reached the line to gain -> new first down");
            }
            catch (Exception e) { if (sLog != null) sLog.LogWarning("SCOREBUG penalty fix (apply) failed: " + e.Message); }
        }
        static void PenText_Post(object __instance, object penalty, ref string __result)
        {
            try
            {
                if (!pfdFix || string.IsNullOrEmpty(__result)) return;
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(__result, @"^\d(?:st|nd|rd|th) & IN( from .*)$");
                if (!m.Success) return;
                MethodInfo gy = penalty.GetType().GetMethod("GetPenaltyYards", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[0], null);
                MethodInfo fp = __instance.GetType().GetMethod("FindAcceptPenaltyFieldPosition", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (gy == null || fp == null) return;
                float pos = PfdF(fp.Invoke(__instance, new object[] { gy.Invoke(penalty, null) })), fd = PfdF(XGet(__instance, "firstDown"));
                if (Math.Abs(pos - fd) > 0.02f * PfdYard()) return;    // genuinely short of the line: real "inches"
                __result = "1st & 10" + m.Groups[1].Value;
                Type pt = FindTypeAny("PenaltyManager"); object pm = null;
                if (pt != null) { FieldInfo fi = pt.GetField("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); if (fi != null) pm = fi.GetValue(null); else { PropertyInfo pi = pt.GetProperty("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); if (pi != null) pm = pi.GetValue(null, null); } }
                if (pm != null) XSet(pm, "downIfAccept", 1);
            }
            catch { }
        }


        // ---- decision (v1.15.1): part 2 of the call starts the moment the game applies / declines the penalty (works for AI and human)
        static string refPopSlug = "", refPopSide = "", refEarlySlug = ""; static int refPopNum = -1, refPopYds; static bool refPopSt; static float refPopAt = -999f, refEarlyAt = -999f; static string refPopName = "";
        static void RefAccept_Post() { musPenDecidedAt = Time.realtimeSinceStartup; try { RefDecide(true, "accepted"); } catch { } }
        static void RefDecline_Post() { musPenDecidedAt = Time.realtimeSinceStartup; try { RefDecide(false, "declined"); } catch { } try { if (selfInst != null) selfInst.PaDeclinedTd(); } catch { } }
        static bool RefGameFlag(string name)
        {
            try
            {
                Type g = FindTypeAny("Game"); if (g == null) return false;
                PropertyInfo pr = g.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (pr != null) { object v = pr.GetValue(null, null); return v is bool && (bool)v; }
                FieldInfo f = g.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (f != null) { object v = f.GetValue(null); return v is bool && (bool)v; }
            }
            catch { }
            return false;
        }
        static void RefDecide(bool accepted, string src)
        {
            float now = Time.realtimeSinceStartup;
            if (!refOn || !refInMatch || refPopSlug.Length == 0 || now - refPopAt > 120f) return;
            string slug = refPopSlug; refPopSlug = ""; refEarlySlug = slug; refEarlyAt = now;
            RefEnqueue(RefBuild(slug, refPopSide, refPopNum, refPopYds, "", accepted, refPopSt, "p2",
                "decision (" + src + "): " + refPopName + " / " + (accepted ? "accepted" : "declined") + " / next=" + (accepted ? refAccD : refDecD), accepted ? refAccD : refDecD));
        }
        // ---------------------------------------------------------------- referee audio (v1.11.0)
        // Plays the clips in Mods/ScoreBug/audio/referee (referee_folder). Penalties come from the game's play text (FLAG: Penalty Details: ...),
        // quarter / half / game calls from the game's own quarter banner, the two-minute warning from the game clock.
        static bool refOn = true, refWaitComm = false, refErrOnce, refFx = true, refFxDirty = true;
        static float refVol = 1f, refGap = 0f, refLeadGap = -0.08f, refEchoMs = 140f, refEchoMix = 0.3f, refEchoFb = 40f, refLp = 4200f, refHp = 280f, refDist = 0f;
        static string refReverb = "Arena"; static float refRevMix = 1f, refRevDecayMs = 0f;
        static bool refYards = false; static bool refResDist = true; static string refAccD = "", refDecD = "";
        static string refLastForm = ""; static float refLastFormAt = -999f;
        static string refP1Slug = ""; static float refP1At = -999f;
        static string refFolderCfg = "", refTestPending = "";
        class RefCall { public List<string> clips = new List<string>(); public string why = ""; public string crowd = ""; public int crowdAt = -1; }
        static readonly Queue<RefCall> refCalls = new Queue<RefCall>();
        static readonly HashSet<string> refSeen = new HashSet<string>();
        static readonly Dictionary<string, float> refLastAt = new Dictionary<string, float>();
        static readonly HashSet<string> refMissing = new HashSet<string>();
        static string refDirNow = "";
        static bool refInMatch;
        static readonly System.Text.RegularExpressions.Regex refRx = new System.Text.RegularExpressions.Regex(
            @"Penalty Details:\s*(.+?) by (?:#(\d+)\s)?.*?against the (Offense|Defense) for (-?\d+) yards?\.\s*(.*?)\s*-\s*(accepted|declined)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static readonly System.Text.RegularExpressions.Regex refPopRx = new System.Text.RegularExpressions.Regex(
            @"^(.*?)(?:\s+(\d+)\s+YARDS?)?\s*-?\s*AGAINST THE (OFFENSE|DEFENSE)\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static readonly HashSet<string> refPreSnap = new HashSet<string> { "foul_false_start", "foul_neutral_zone_infraction", "foul_encroachment", "foul_delay_of_game" };
        static readonly HashSet<string> refPersonal = new HashSet<string> { "foul_unnecessary_roughness", "foul_roughing_the_passer", "foul_roughing_the_kicker", "foul_face_mask", "foul_horse_collar_tackle", "foul_clipping", "foul_use_of_helmet" };

        static string RefSlug(string name)
        {
            string low = name.ToLowerInvariant();
            StringBuilder sb = new StringBuilder();
            foreach (char ch in low) sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
            string words = string.Join("_", sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            string flat = words.Replace("_", "");
            if (flat.Contains("holding") && !flat.Contains("facemask")) return "foul_holding";
            if (flat.Contains("passinterference")) return "foul_pass_interference";
            if (flat == "offsides" || flat == "offside") return "foul_offside";
            if (flat == "facemask") return "foul_face_mask";
            return "foul_" + words;
        }

        static string paDirNow = "", paFolderCfg = ""; static float paVol = 1f, paNamesVol = 1f, paGap = -0.1f; static bool paLastHurry, paHurrySetup = false, paCutOld = true, paCatchProbe = false, paYardLabels = true, paHurry = true, paHurryNow, paHurryYards; float paHurrySampleAt, paCatchPrev;
        static string RefDirFor(string clip) { return clip.StartsWith("pa_") ? paDirNow : clip.StartsWith("fn_") ? paFnDir : clip.StartsWith("ln_") ? paLnDir : refDirNow; }   // the announcer's clips (pa_*) live in their own folder
        static bool RefHave(string clip) { return File.Exists(Path.Combine(RefDirFor(clip), clip + ".wav")); }

        // a random clip among pa_<prefix>_1, _2 ... (hype versions: pa_<prefix>_1_h ...); the hype list is used when hype is asked for and any exist, otherwise the neutral list (or whichever exists)
        static string PaVariant(string prefix, bool hype)
        {
            try
            {
                string d = paDirNow; if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) return null;
                List<string> n = new List<string>(), hv = new List<string>();
                foreach (string f in Directory.GetFiles(d, prefix + "_*.wav"))
                {
                    string st = Path.GetFileNameWithoutExtension(f);
                    if (System.Text.RegularExpressions.Regex.IsMatch(st, "^" + prefix + @"_\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) n.Add(st);
                    else if (System.Text.RegularExpressions.Regex.IsMatch(st, "^" + prefix + @"_\d+_h$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) hv.Add(st);
                }
                List<string> pick = (hype && paHype && hv.Count > 0) ? hv : (n.Count > 0 ? n : hv);
                return pick.Count == 0 ? null : pick[new System.Random().Next(pick.Count)];
            }
            catch { return null; }
        }

        static void RefEnqueue(RefCall c)
        {
            if (c == null || c.clips.Count == 0) return;
            if (refCalls.Count > 8) return;
            refCalls.Enqueue(c);
        }

        // accurate = the play text is the play being flagged (the after-the-decision log line). When the penalty bar pops up the newest log text is still the
        // PREVIOUS play (e.g. the kickoff), so then only fouls that exist only on kicks may use it.
        static bool RefIsSpecialTeams(string slug, string form, float formAt, bool accurate)
        {
            if (slug == "foul_kickoff_out_of_bounds") return true;
            if (refPreSnap.Contains(slug) || string.IsNullOrEmpty(form)) return false;
            if (!accurate && slug != "foul_running_into_the_kicker" && slug != "foul_roughing_the_kicker") return false;
            if (Time.realtimeSinceStartup - formAt > 60f) return false;
            return form.Contains("KICKOFF") || form.Contains("PUNT") || form.Contains("KICK RETURN");
        }

        static void RefNumber(List<string> l, int n) { RefNumber(l, n, true); }
        static void RefNumber(List<string> l, int n, bool withWord)
        {
            if (n < 0 || n > 99) return;
            List<string> t = new List<string>();
            if (n <= 19 || n % 10 == 0) t.Add("num_" + n); else { t.Add("num_" + (n / 10 * 10) + "_lead"); t.Add("num_" + (n % 10)); }
            foreach (string c in t) if (!RefHave(c)) return;
            if (withWord && RefHave("num_number")) l.Add("num_number");   // the spoken word "Number"
            l.AddRange(t);
        }

        // phase "p1" = the call when the penalty bar pops up (foul, who, number); "p2" = after the decision (yards + result, or declined); "full" = both
        static RefCall RefBuild(string slug, string side, int num, int yds, string res, bool accepted, bool st, string phase, string why, string nextDown)
        {
            RefCall c = new RefCall { why = why };
            if (phase != "p2")
            {
                if (refPersonal.Contains(slug)) c.clips.Add("foul_personal_foul");
                c.clips.Add(slug);
                c.crowdAt = c.clips.Count;   // the side word (offense / defense / kicking / receiving) comes next
                if (st && RefHave("side_kicking") && RefHave("side_receiving")) c.clips.Add(side == "offense" ? "side_kicking" : "side_receiving");
                else c.clips.Add(side == "offense" ? "side_offense" : "side_defense");
                if (num >= 0) RefNumber(c.clips, num);
            }
            if (phase != "p1")
            {
                bool listed = false;
                List<string> dn = new List<string>();
                System.Text.RegularExpressions.Match dm = System.Text.RegularExpressions.Regex.Match(nextDown ?? "", @"^(\d)&(\d+|goal|inches)$");
                if (dm.Success && RefHave("down_" + dm.Groups[1].Value))
                {
                    dn.Add("down_" + dm.Groups[1].Value);
                    if (dm.Groups[2].Value == "goal") { }   // "and goal" is not spoken: just the down
                    else if (dm.Groups[2].Value == "inches") { }   // "first and inches": just the down
                    else if (refResDist) { int dist; int.TryParse(dm.Groups[2].Value, out dist); RefNumber(dn, dist, false); }
                    listed = true;
                }
                if (!accepted) { c.clips.Add("side_declined"); if (listed) c.clips.AddRange(dn); }
                else
                {
                    if (refYards)   // the referee leaves the yardage out; the PA announcer will use these clips
                    {
                        if (slug == "foul_pass_interference" && side == "defense") c.clips.Add("yds_spot");
                        else if (yds == 5 || yds == 10 || yds == 15) c.clips.Add("yds_" + yds);
                    }
                    if (listed) c.clips.AddRange(dn);
                    else if (res.Contains("loss")) c.clips.Add("res_loss_of_down");
                    else if (res.Contains("first")) c.clips.Add("res_first_down");
                    // "repeat the down" is never spoken: with no readable down the call simply ends
                }
            }
            return c;
        }

        // called from the play-text hook (main thread) with the game's full text for the current play
        static string sfxPlayText = ""; static float sfxPlayTextAt = -99f;
        static void RefFromPlayText(string text)
        {
            sfxPlayText = text ?? ""; sfxPlayTextAt = Time.realtimeSinceStartup; try { PaLearn(text); } catch { }
            string[] segs = text.Split('|');
            string form = segs.Length >= 3 ? segs[2].ToUpperInvariant() : "";
            if (segs.Length >= 3) { refLastForm = form; refLastFormAt = Time.realtimeSinceStartup; }
            if (!refOn || !refInMatch || refDirNow.Length == 0) return;
            int cut = text.IndexOf("|", text.IndexOf("|") + 1);
            string head = text.Substring(0, cut > 0 ? cut : Math.Min(60, text.Length));
            foreach (System.Text.RegularExpressions.Match m in refRx.Matches(text))
            {
                string key = head + "#" + m.Value;
                if (!refSeen.Add(key)) continue;
                if (refSeen.Count > 400) { refSeen.Clear(); refSeen.Add(key); }
                string name = m.Groups[1].Value.Trim(), side = m.Groups[3].Value.ToLowerInvariant(), res = m.Groups[5].Value.ToLowerInvariant();
                int num = -1; if (m.Groups[2].Success) int.TryParse(m.Groups[2].Value, out num);
                int yds; int.TryParse(m.Groups[4].Value, out yds);
                bool accepted = m.Groups[6].Value.ToLowerInvariant() == "accepted";
                string slug = RefSlug(name);
                if (!RefHave(slug)) { if (refMissing.Add(slug)) Debug_Warn("SCOREBUG referee: no clip " + slug + ".wav for '" + name + "'"); continue; }
                if (refEarlySlug == slug && Time.realtimeSinceStartup - refEarlyAt < 90f) { refEarlySlug = ""; refP1Slug = ""; continue; }   // already spoken at decision time
                bool had = refP1Slug == slug && Time.realtimeSinceStartup - refP1At < 90f;
                if (had) refP1Slug = "";
                bool st = RefIsSpecialTeams(slug, form, Time.realtimeSinceStartup, false);
                RefEnqueue(RefBuild(slug, side, num, yds, res, accepted, st, had ? "p2" : "full",
                    (had ? "decision: " : "log: ") + name + " / " + side + (num >= 0 ? " #" + num : "") + " / " + yds + " yds / " + res + " / " + (accepted ? "accepted" : "declined") + (st ? " / special teams" : ""), had ? (accepted ? refAccD : refDecD) : ""));
            }
        }
        static readonly List<string> refWarn = new List<string>();
        static void Debug_Warn(string m) { refWarn.Add(m); }

        // ---- polling (instance)
        string refLastBanner = "", refQtrKey = ""; float refPrevSecs = -1f; bool refTwoDone;
        RefCall refCur; int refIdx; float refNext, refWaitSince;
        Component refSrc; Type refTAS, refTAC; readonly Dictionary<string, object> refClips = new Dictionary<string, object>();

        void RefUpdate()
        {
            refInMatch = sbSc != null && sbSc.gameObject != null; anScore = sbSc; try { FlagTracePoll(); } catch (Exception e) { ftEnd = 0f; Logger.LogWarning("SCOREBUG flag_trace failed: " + e.Message); } try { AnAuditionPoll(); } catch (Exception e) { anAuditIdx = 0; Logger.LogWarning("SCOREBUG announcer audition failed: " + e.Message); }
            if (refWarn.Count > 0) { foreach (string w in refWarn) Logger.LogWarning(w); refWarn.Clear(); }
            string f = refFolderCfg.Length > 0 ? refFolderCfg : Path.Combine("audio", "referee");
            refDirNow = Path.IsPathRooted(f) ? f : Path.Combine(dir, f);
            string pf = paFolderCfg.Length > 0 ? paFolderCfg : Path.Combine("audio", "PA");
            paDirNow = Path.IsPathRooted(pf) ? pf : Path.Combine(dir, pf);
            string ff = paFnCfg.Length > 0 ? paFnCfg : Path.Combine("audio", "AxisFirstNames"), lf = paLnCfg.Length > 0 ? paLnCfg : Path.Combine("audio", "AxisLastNames");
            paFnDir = Path.IsPathRooted(ff) ? ff : Path.Combine(dir, ff); paLnDir = Path.IsPathRooted(lf) ? lf : Path.Combine(dir, lf);
            if (refTestPending.Length > 0)
            {
                string tp = refTestPending; refTestPending = "";
                RefCall tc = new RefCall { why = "test" };
                foreach (string part in tp.Split(new[] { ',', '+', ' ' }, StringSplitOptions.RemoveEmptyEntries)) tc.clips.Add(part.Trim());
                RefEnqueue(tc);
            }
            if (!refOn) { refCalls.Clear(); refCur = null; return; }
            if (refInMatch) { RefPenaltyPoll(); RefBannerPoll(); RefClockPoll(); RefTimeoutPoll(); }
            if (refFxDirty && refSrc != null) { refFxDirty = false; try { RefApplyFx(); } catch (Exception ex) { Logger.LogWarning("SCOREBUG referee fx: " + ex.Message); } }
            RefKeepAlive();
            RefPlayback();
        }

        // the accept / decline buttons say what the next down would be ("1st & 5 from COL 14"); remember both so the call after the decision can say the resulting down
        string refBtnDump = "", refBtnKey = "";
        // searches every text in the penalty window for "1st & 5" style text and decides accept/decline by the names of the objects above it
        void RefReadButtons()
        {
            if (sbPen == null) return;
            Type tt = FindType("TMPro.TMP_Text"); if (tt == null) return;
            MethodInfo gc = typeof(Component).GetMethod("GetComponentsInChildren", new Type[] { typeof(Type), typeof(bool) });
            Array arr = gc == null ? null : gc.Invoke(sbPen.transform, new object[] { tt, true }) as Array; if (arr == null) return;
            string a = "", d = ""; StringBuilder seen = new StringBuilder();
            foreach (object o in arr)
            {
                Component c = o as Component; if (c == null) continue;
                string x = TextOf(c); if (string.IsNullOrEmpty(x)) continue;
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(x, @"(\d)\s*(?:st|nd|rd|th)\s*&\s*(\d+|goal|inches|in)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string dist0 = m.Groups[2].Value.ToLowerInvariant(); if (dist0 == "in") dist0 = "inches";
                string dn = m.Groups[1].Value + "&" + dist0;
                string path = ""; for (Transform t = c.transform; t != null && t != sbPen.transform; t = t.parent) path = t.name + "/" + path;
                seen.Append("[" + path + " = " + x.Replace("\n", " ") + "] ");
                // the nearest object above the text that names exactly one of the two words decides ("Accept / Decline" names both, so it is skipped)
                int which = 0;
                for (Transform t2 = c.transform; t2 != null && t2 != sbPen.transform && which == 0; t2 = t2.parent)
                {
                    string nm = t2.name.ToLowerInvariant(); bool ha = nm.Contains("accept"), hd = nm.Contains("decline");
                    if (ha && !hd) which = 1; else if (hd && !ha) which = 2;
                }
                if (which == 0) { string xl = x.ToLowerInvariant(); if (xl.Contains("decline") && !xl.Contains("accept")) which = 2; else if (xl.Contains("accept") && !xl.Contains("decline")) which = 1; }
                if (which == 2) d = dn; else if (which == 1) a = dn;
            }
            if (a.Length > 0) refAccD = a;
            if (d.Length > 0) refDecD = d;
            string dump = "accept=" + refAccD + " decline=" + refDecD + (a.Length == 0 && d.Length == 0 ? "  (nothing found; matches: " + seen + ")" : "");
            if (dump != refBtnDump) { refBtnDump = dump; Logger.LogInfo("SCOREBUG referee: penalty buttons " + dump); }
        }

        static string RefBtnDown(Transform t)
        {
            if (t == null) return "";
            Type tt = FindType("TMPro.TMP_Text"); if (tt == null) return "";
            MethodInfo gc = typeof(Component).GetMethod("GetComponentsInChildren", new Type[] { typeof(Type), typeof(bool) });
            Array arr = gc == null ? null : gc.Invoke(t, new object[] { tt, true }) as Array; if (arr == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (object o in arr) { string x = TextOf(o as Component); if (!string.IsNullOrEmpty(x)) sb.Append(x).Append(' '); }
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(sb.ToString(), @"(\d)\s*(?:st|nd|rd|th)\s*&\s*(\d+|goal)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value + "&" + m.Groups[2].Value.ToLowerInvariant() : "";
        }

        // home team penalised -> boo, away team penalised -> cheer ("" when it cannot be told)
        string RefCrowdFor(string side, string name)
        {
            int ball = SfxBall(); int pen = 0;
            if (ball != 0) pen = side == "offense" ? ball : 3 - ball;
            Logger.LogInfo("SCOREBUG crowd: " + name + " on the " + side + " -> " + (pen == 1 ? "HOME penalised (negative)" : pen == 2 ? "AWAY penalised (positive)" : "team unknown, no reaction") + " [ball: " + (ball == 1 ? "home" : ball == 2 ? "away" : "?") + "]");
            return pen == 1 ? "crowd_negative" : pen == 2 ? "crowd_positive" : "";
        }

        string refPenKey = "";
        // the moment the game's penalty bar pops up: say the foul, who, and the player's number
        void RefPenaltyPoll()
        {
            if (sbPen == null || sbPen.gameObject == null) return;
            object pv = XCall(sbPen, "IsVisible");
            string what = SbT(sbPen, "penaltyCommitted_Txt").ToUpperInvariant().Trim();
            bool vis = pv is bool && (bool)pv && what.Length > 0 && what != "HOLDING 15 YARDS - AGAINST THE DEFENSE";
            if (!vis) { refPenKey = ""; return; }
            string num = XGet(sbPen, "penalizedPlayer") == null ? "" : SbT(sbPen, "playerNumber_Txt").TrimStart('#').Trim();
            string key = what + "#" + num;
            bool isNew = key != refPenKey;
            if (isNew) { refAccD = ""; refDecD = ""; refBtnDump = ""; }     // a new penalty never inherits the last one's downs
            RefReadButtons();
            if (!isNew) return;
            refPenKey = key;
            System.Text.RegularExpressions.Match m = refPopRx.Match(what);
            if (!m.Success) { Logger.LogInfo("SCOREBUG referee: cannot read penalty bar text '" + what + "'"); return; }
            string name = m.Groups[1].Value.Trim(), side = m.Groups[3].Value.ToLowerInvariant();
            int yds = 0; int.TryParse(m.Groups[2].Value, out yds);
            int n = -1; int.TryParse(num, out n); if (num.Length == 0) n = -1;
            string slug = RefSlug(name);
            if (!RefHave(slug)) { if (refMissing.Add(slug)) Logger.LogWarning("SCOREBUG referee: no clip " + slug + ".wav for '" + name + "'"); return; }
            if (refP1Slug == slug && Time.realtimeSinceStartup - refP1At < 5f) return;
            refP1Slug = slug; refP1At = Time.realtimeSinceStartup;
            // a PrePlay foul is logged on the PREVIOUS play's entry (e.g. the punt), so that play's formation says nothing about it
            object pnl = XGet(sbPen, "penalty"); object tv = pnl == null ? null : XGet(pnl, "time"); string ptime = tv == null ? "" : tv.ToString();
            // the game's own live play flags (Game.IsKickoff / IsPunt / IsPuntDefense): true only while a kick play is the current play
            bool gKo = RefGameFlag("IsKickoff"), gPu = RefGameFlag("IsPunt"), gPd = RefGameFlag("IsPuntDefense"), gSt = RefGameFlag("IsSpecialTeamsPlay");
            bool st = ptime == "PrePlay" ? slug == "foul_kickoff_out_of_bounds" : (gKo || gPu || gPd || RefIsSpecialTeams(slug, refLastForm, refLastFormAt, false));   // PrePlay fouls belong to the NEXT snap, whose flags are not set yet
            if (ptime == "PrePlay" && (slug == "foul_delay_of_game" || slug == "foul_false_start" || slug == "foul_encroachment" || slug == "foul_neutral_zone_infraction" || slug == "foul_offside")) SfxWhistleOnce();
            refPopSlug = slug; refPopSide = side; refPopNum = n; refPopYds = yds; refPopSt = st; refPopAt = Time.realtimeSinceStartup; refPopName = name;
            RefCall pcall = RefBuild(slug, side, n, yds, "", true, st, "p1", "penalty bar: " + name + " / " + side + (n >= 0 ? " #" + n : "") + " / time=" + (ptime.Length > 0 ? ptime : "?") + " / flags ko=" + gKo + " punt=" + gPu + " puntD=" + gPd + " st=" + gSt + (st ? " / special teams" : ""), "");
            pcall.crowd = RefCrowdFor(side, name); RefEnqueue(pcall);
        }

        // Keeps the referee's audio source running on a silent looping clip. Unity cuts a filter's reverb/echo tail the moment its source stops,
        // so with the source always "playing" every tail rings out to the end.
        object refSilence; float refAliveNext;
        void RefKeepAlive()
        {
            if (refSrc == null || refTAS == null) return;
            float now = Time.realtimeSinceStartup;
            if (now < refAliveNext) return;
            refAliveNext = now + 1f;
            PropertyInfo ip = refTAS.GetProperty("isPlaying");
            if (ip != null && (bool)ip.GetValue(refSrc, null)) return;
            if (refTAC == null) refTAC = FindType("UnityEngine.AudioClip");
            if (refSilence == null)
            {
                MethodInfo cr = refTAC.GetMethod("Create", new Type[] { typeof(string), typeof(int), typeof(int), typeof(int), typeof(bool) });
                refSilence = cr.Invoke(null, new object[] { "ref_silence", 8000, 1, 8000, false });
                MethodInfo sd = refTAC.GetMethod("SetData", new Type[] { typeof(float[]), typeof(int) });
                sd.Invoke(refSilence, new object[] { new float[8000], 0 });
            }
            PropertyInfo cp = refTAS.GetProperty("clip"); if (cp != null) cp.SetValue(refSrc, refSilence, null);
            PropertyInfo lp = refTAS.GetProperty("loop"); if (lp != null) lp.SetValue(refSrc, true, null);
            MethodInfo pl = refTAS.GetMethod("Play", Type.EmptyTypes); if (pl != null) pl.Invoke(refSrc, null);
        }

        // stadium-speaker sound: band-limit, a little grit, slap-back echo and a big-room reverb on the referee's audio source
        void RefApplyFx()
        {
            if (refSrc == null) return;
            GameObject go = refSrc.gameObject;
            FxSet(go, "UnityEngine.AudioHighPassFilter", refFx && refHp > 0f, "cutoffFrequency", refHp);
            FxSet(go, "UnityEngine.AudioLowPassFilter", refFx && refLp > 0f, "cutoffFrequency", refLp);
            FxSet(go, "UnityEngine.AudioDistortionFilter", refFx && refDist > 0f, "distortionLevel", refDist);
            Component echo = FxSet(go, "UnityEngine.AudioEchoFilter", refFx && refEchoMix > 0f, "delay", refEchoMs);
            if (echo != null) { FxProp(echo, "decayRatio", Math.Max(0f, Math.Min(100f, refEchoFb)) / 100f); FxProp(echo, "wetMix", refEchoMix); FxProp(echo, "dryMix", 1f); }
            bool rv = refFx && refReverb.Length > 0 && refReverb.ToLowerInvariant() != "off";
            Component rc = FxSet(go, "UnityEngine.AudioReverbFilter", rv, null, 0f);
            if (rc != null && rv)
            {
                // Unity ignores every reverb setting except while the preset is "User", so: load the chosen preset, copy the values it set,
                // switch to User, put the values back, then apply the mix and decay on top
                FxProp(rc, "reverbPreset", "Off"); FxProp(rc, "reverbPreset", refReverb);
                bool custom = refRevDecayMs > 0f || Math.Abs(refRevMix - 1f) > 0.001f;
                string[] names = { "dryLevel", "room", "roomHF", "roomLF", "decayTime", "decayHFRatio", "reflectionsLevel", "reflectionsDelay", "reverbLevel", "reverbDelay", "hfReference", "lfReference", "diffusion", "density" };
                Dictionary<string, float> vals = new Dictionary<string, float>();
                foreach (string n in names) { float v; if (FxGet(rc, n, out v)) vals[n] = v; }
                Logger.LogInfo("SCOREBUG referee fx: reverb " + refReverb + " preset values: decayTime=" + (vals.ContainsKey("decayTime") ? vals["decayTime"].ToString("F2", CultureInfo.InvariantCulture) : "?") + " reverbLevel=" + (vals.ContainsKey("reverbLevel") ? vals["reverbLevel"].ToString("F0", CultureInfo.InvariantCulture) : "?") + (custom ? "  (custom mix/decay on)" : ""));
                if (custom)
                {
                    FxProp(rc, "reverbPreset", "User");
                    foreach (KeyValuePair<string, float> kv in vals) FxProp(rc, kv.Key, kv.Value);
                    if (refRevDecayMs > 0f) FxProp(rc, "decayTime", Math.Max(0.1f, Math.Min(20f, refRevDecayMs / 1000f)));
                    if (Math.Abs(refRevMix - 1f) > 0.001f)
                    {
                        float mb = 2000f * (float)Math.Log10(Math.Max(refRevMix, 0.0001f));   // reverb amplitude scale, in millibels
                        FxAdd(rc, "reverbLevel", mb, -10000f, 2000f); FxAdd(rc, "reflectionsLevel", mb, -10000f, 1000f);
                    }
                }
            }
        }

        static bool FxGet(object o, string name, out float v)
        {
            v = 0f;
            try { PropertyInfo p = o.GetType().GetProperty(name); if (p == null) return false; v = Convert.ToSingle(p.GetValue(o, null), CultureInfo.InvariantCulture); return true; }
            catch { return false; }
        }

        static Component FxSet(GameObject go, string typeName, bool on, string prop, float val)
        {
            Type t = FindType(typeName); if (t == null) return null;
            Component c = go.GetComponent(t);
            if (!on) { if (c != null) FxProp(c, "enabled", false); return null; }
            if (c == null) c = go.AddComponent(t);
            if (c == null) return null;
            FxProp(c, "enabled", true);
            if (prop != null) FxProp(c, prop, val);
            return c;
        }

        static void FxAdd(object o, string name, float add, float lo, float hi)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty(name); if (p == null) return;
                float cur = Convert.ToSingle(p.GetValue(o, null), CultureInfo.InvariantCulture);
                p.SetValue(o, Math.Max(lo, Math.Min(hi, cur + add)), null);
            }
            catch { }
        }

        static void FxProp(object o, string name, object v)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty(name); if (p == null) return;
                object val = p.PropertyType.IsEnum ? Enum.Parse(p.PropertyType, v.ToString(), true) : Convert.ChangeType(v, p.PropertyType, CultureInfo.InvariantCulture);
                p.SetValue(o, val, null);
            }
            catch { }
        }

        void RefOnce(string key, float within, RefCall c)
        {
            float last; float now = Time.realtimeSinceStartup;
            if (refLastAt.TryGetValue(key, out last) && now - last < within) return;
            refLastAt[key] = now;
            RefEnqueue(c);
        }

        void RefBannerPoll()
        {
            if (qbWin == null || qbWin.gameObject == null) return;
            Component cg = XGet(qbWin, "mainWindow_CG") as Component;
            float alpha = 0f;
            if (cg != null) { PropertyInfo ap = cg.GetType().GetProperty("alpha"); if (ap != null) alpha = Convert.ToSingle(ap.GetValue(cg, null)); }
            string txt = SbT(qbWin, "announcementText").Trim().ToUpperInvariant();
            bool show = alpha > 0.02f && txt.Length > 0 && qbWin.gameObject.activeInHierarchy;
            if (!show) { refLastBanner = ""; return; }
            if (txt == refLastBanner) return;
            refLastBanner = txt;
            string clip = null;
            if (txt.Contains("TWO MINUTE") || txt.Contains("2 MINUTE") || txt.Contains("2-MINUTE")) clip = "clock_two_min";
            else if (txt.Contains("OVERTIME") || txt == "OT") clip = "clock_ot_start";
            else if (txt.Contains("HALF")) clip = "clock_end_q2";
            else if (txt.Contains("FINAL") || txt.Contains("GAME OVER") || txt.Contains("END OF GAME")) clip = "clock_end_game";
            else if (txt.Contains("END"))
            {
                if (txt.Contains("1ST")) clip = "clock_end_q1";
                else if (txt.Contains("2ND")) clip = "clock_end_q2";
                else if (txt.Contains("3RD")) clip = "clock_end_q3";
                else if (txt.Contains("4TH"))
                {
                    int h = 0, a = 0;
                    bool ok = int.TryParse((TextOf(GetC("homeScore_Txt")) ?? "").Trim(), out h) && int.TryParse((TextOf(GetC("awayScore_Txt")) ?? "").Trim(), out a);
                    clip = ok && h != a ? "clock_end_game" : "clock_end_q4";
                }
            }
            Logger.LogInfo("SCOREBUG referee: banner '" + txt + "' -> " + (clip ?? "(no clip)"));
            if (clip == null || !RefHave(clip)) return;
            RefCall c = new RefCall { why = "banner " + txt }; c.clips.Add(clip);
            RefOnce(clip, clip == "clock_two_min" ? 8f : 60f, c);
        }

        string refLastTimeout = ""; bool refTimeoutWarned;
        // a timeout is called: the scoreboard's own "ATL TIMEOUT" popup shows
        void RefTimeoutPoll()
        {
            if (sbSc == null) return;
            Component cg = XGet(sbSc, "timeoutPopup_CG") as Component, tx = XGet(sbSc, "timeoutPopup_Txt") as Component;
            if (cg == null || tx == null) { if (!refTimeoutWarned) { refTimeoutWarned = true; Logger.LogWarning("SCOREBUG referee: timeout popup not found on the scoreboard - timeout call disabled"); } return; }
            float alpha = 0f; PropertyInfo ap = cg.GetType().GetProperty("alpha"); if (ap != null) alpha = Convert.ToSingle(ap.GetValue(cg, null));
            string txt = SbTxtOf(tx).Trim().ToUpperInvariant();
            bool show = alpha > 0.02f && txt.Length > 0 && cg.gameObject.activeInHierarchy;
            if (!show) { refLastTimeout = ""; return; }
            if (txt == refLastTimeout) return;
            refLastTimeout = txt;
            Logger.LogInfo("SCOREBUG referee: timeout popup '" + txt + "'" + (RefHave("clock_timeout") ? "" : " (clip clock_timeout missing)"));
            if (!RefHave("clock_timeout")) return;
            if (refTwoPending || Time.realtimeSinceStartup - refTwoFiredAt < 15f) { Logger.LogInfo("SCOREBUG referee: timeout call skipped (the two-minute warning stops the clock)"); return; }
            RefCall c = new RefCall { why = "timeout " + txt }; c.clips.Add("clock_timeout");
            RefOnce("clock_timeout", 20f, c);
        }

        static int RefClockSecs(string t)
        {
            if (t == null) return -1;
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(t, @"^\s*(\d+):(\d\d)\s*$");
            if (!m.Success) return -1;
            return int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value);
        }

        float refTwoFiredAt = -99f; bool refTwoPending; float refTwoBannerUntil; bool refEndPending, refEndDone; float refEndAt; static float refEndDelay = 2f;
        static bool RefIsOt(string qk) { return qk.Contains("OT") || qk.StartsWith("5"); }
        void RefEndFire(string qk, bool now)
        {
            if (!now && Time.realtimeSinceStartup < refEndAt) return;
            refEndPending = false; string clip;
            if (qk.StartsWith("2")) clip = "clock_end_q2";
            else if (qk.StartsWith("4")) { int h = MusScore("homeScore_Txt"), a = MusScore("awayScore_Txt"); if (!(now && h >= 0 && a >= 0 && h == a)) return; clip = "clock_end_q4"; }   // tied at 0:00: the game goes to overtime; otherwise the final-score screen decides (RefFinalPoll)
            else return;
            Logger.LogInfo("SCOREBUG referee: end of period '" + qk + "' (clock 0:00) -> " + clip + (RefHave(clip) ? "" : " (clip missing)"));
            if (!RefHave(clip)) return;
            RefCall rc = new RefCall { why = "end of " + qk }; rc.clips.Add(clip); RefOnce(clip, 60f, rc);
        }
        // the "end of the game" call waits for the game's final-score screen
        List<Type> refFinalTypes; float refFinalNext; string refFinalSeen = ""; float refFinalAt;
        static readonly string[] refFinalKw = { "finalscore", "postgame", "gameover", "gamesummary", "endofgame", "finalstat", "gamefinal", "finalbox", "endgame" };
        bool RefFinalUiShown()
        {
            if (refFinalTypes == null)
            {
                refFinalTypes = new List<Type>();
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string an = a.GetName().Name; if (!an.StartsWith("Assembly-CSharp")) continue;
                    Type[] all; try { all = a.GetTypes(); } catch (ReflectionTypeLoadException e) { all = e.Types; } catch { continue; }
                    foreach (Type t in all)
                    {
                        if (t == null) continue; string n = t.Name.ToLowerInvariant(); bool hit = false;
                        foreach (string k in refFinalKw) if (n.Contains(k)) { hit = true; break; }
                        if (!hit) continue;
                        for (Type b = t.BaseType; b != null; b = b.BaseType) if (b.Name == "MonoBehaviour") { refFinalTypes.Add(t); break; }
                    }
                }
                Logger.LogInfo("SCOREBUG referee: final-score screen candidates: " + (refFinalTypes.Count == 0 ? "(none)" : string.Join(", ", refFinalTypes.ConvertAll<string>(delegate (Type x) { return x.Name; }).ToArray())));
            }
            foreach (Type t in refFinalTypes)
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(t))
                {
                    Component c = o as Component;
                    if (c != null && c.gameObject.scene.IsValid() && c.gameObject.activeInHierarchy) { if (refFinalSeen != t.Name) { refFinalSeen = t.Name; Logger.LogInfo("SCOREBUG referee: final-score screen up (" + t.Name + ")"); } return true; }
                }
            return false;
        }

        void RefFinalPoll(string qk, float now)
        {
            if (now < refFinalNext) return; refFinalNext = now + 0.4f;
            if (refFinalTypes != null && refFinalTypes.Count == 0 && refFinalAt == 0f) { refFinalAt = now + refEndDelay; Logger.LogWarning("SCOREBUG referee: no final-score screen class found - end of game will play " + refEndDelay + " s after the last play ends (run find_types final,game,over,summary)"); }
            if (refFinalAt == 0f && RefFinalUiShown()) refFinalAt = now + refEndDelay;
            if (refFinalTypes != null && refFinalTypes.Count == 0 && refFinalAt == 0f) return;
            if (refFinalAt == 0f || now < refFinalAt) { if (refFinalAt == 0f && refFinalTypes != null && refFinalTypes.Count == 0) { } return; }
            refEndPending = false; refFinalAt = 0f;
            Logger.LogInfo("SCOREBUG referee: end of game (" + qk + ") -> clock_end_game" + (RefHave("clock_end_game") ? "" : " (clip missing)"));
            if (RefHave("clock_end_game")) { RefCall rc = new RefCall { why = "end of game" }; rc.clips.Add("clock_end_game"); RefOnce("clock_end_game", 60f, rc); }
        }

        // clock to M:SS remaining in the current quarter (same method as set_clock), then refresh the scoreboard text
        void ClockToSecs(int rem)
        {
            Type tm = FindTypeAny("TimeManager"); if (tm == null) return;
            TmCall(tm, "SetGameClockValue", 0f);
            int len = Convert.ToInt32(TmCall(tm, "GetTotalSecondsRemaining")); if (len <= 0) len = rem; if (rem > len) rem = len;
            TmCall(tm, "SetGameClockValue", (float)(len - rem));
            TmCall(tm, "SetDisplayMinutes", rem / 60); TmCall(tm, "SetDisplaySeconds", rem % 60);
            if (sbSc != null)
            {
                MethodInfo sg = sbSc.GetType().GetMethod("SetGameClock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new Type[] { typeof(int), typeof(int) }, null);
                if (sg != null) sg.Invoke(sbSc, new object[] { rem / 60, rem % 60 });
            }
        }

        void RefTwoFire(string qk, string c, string how)
        {
            refTwoFiredAt = Time.realtimeSinceStartup; refTwoDone = true; refTwoPending = false; refTwoBannerUntil = Time.realtimeSinceStartup + 4.5f;
            try { Type tm = FindTypeAny("TimeManager"); if (tm != null) TmCall(tm, "SetTwoMinuteWarningDone", true); } catch { }
            Logger.LogInfo("SCOREBUG two-minute warning (" + how + ") " + qk + " " + c); SfxWhistleOnce();
            if (RefHave("clock_two_min")) { RefCall rc = new RefCall { why = "two-minute warning (" + qk + " " + c + ")" }; rc.clips.Add("clock_two_min"); float lastT; bool dup = refLastAt.TryGetValue("clock_two_min", out lastT) && Time.realtimeSinceStartup - lastT < 8f; Logger.LogInfo("SCOREBUG two-minute warning: referee clip " + (dup ? "already queued " + (Time.realtimeSinceStartup - lastT).ToString("0.0") + " s ago" : "queued")); RefOnce("clock_two_min", 8f, rc); }
            else Logger.LogWarning("SCOREBUG two-minute warning: clip clock_two_min.wav not found in the referee folder");
        }

        void RefClockPoll()
        {
            string q = TextOf(GetC("quarter_Txt")), c = TextOf(GetC("gameClock_Txt"));
            if (q == null || c == null) return;
            int secs = RefClockSecs(c); if (secs < 0) return;
            string qk = q.Trim().ToUpperInvariant();
            if (qk != refQtrKey)
            {
                if (refEndPending) RefEndFire(refQtrKey, true);
                if (refQtrKey.StartsWith("4") && RefIsOt(qk)) { Logger.LogInfo("SCOREBUG referee: overtime starts ('" + qk + "')"); if (RefHave("clock_ot_start")) { RefCall oc = new RefCall { why = "overtime start" }; oc.clips.Add("clock_ot_start"); RefOnce("clock_ot_start", 60f, oc); } }
                refQtrKey = qk; refPrevSecs = -1f; refTwoDone = false; refTwoPending = false; refEndPending = false; refEndDone = false;
            }
            bool lastOfHalf = qk.StartsWith("2") || qk.StartsWith("4");
            bool act = MusFlag("IsPlayActive");
            if (lastOfHalf && !refTwoDone && !refTwoPending && refPrevSecs > 120f && secs <= 120 && secs > 0)
            {
                if (act) { refTwoPending = true; Logger.LogInfo("SCOREBUG two-minute warning: clock passed 2:00 during a play (" + c + "), waiting for the play to end"); }
                else
                {
                    // the clock ran past 2:00 between plays (accelerated clock): stop it at 2:00
                    try { ClockToSecs(120); } catch (Exception ex) { Logger.LogWarning("SCOREBUG two-minute warning: could not set clock: " + ex.Message); }
                    RefTwoFire(qk, "2:00", "clock stopped at 2:00");
                    secs = 120;
                }
            }
            else if (refTwoPending && !act) RefTwoFire(qk, c, "play ended");
            if (!refEndDone && secs == 0 && refPrevSecs > 0f && (qk.StartsWith("2") || qk.StartsWith("4") || RefIsOt(qk))) { refEndDone = true; refEndPending = true; refEndAt = float.MaxValue; refFinalAt = 0f; Logger.LogInfo("SCOREBUG referee: clock hit 0:00 in '" + qk + "'"); }
            if (secs == 0 && refPrevSecs > 0f && !act) SfxWhistleOnce();
            if (refEndPending && qk.StartsWith("2") && !act) { if (refEndAt == float.MaxValue) refEndAt = Time.realtimeSinceStartup + refEndDelay; RefEndFire(qk, false); }
            else if (refEndPending && !qk.StartsWith("2")) RefFinalPoll(qk, Time.realtimeSinceStartup);
            refPrevSecs = secs;
        }

        bool RefCommentaryBusy()
        {
            try
            {
                Type am = FindTypeAny("AudioManager"); if (am == null) return false;
                FieldInfo sf = am.GetField("self", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic); object inst = sf == null ? null : sf.GetValue(null);
                object comm = inst == null ? null : XGet(inst, "commentary"); if (comm == null) return false;
                MethodInfo ip = comm.GetType().GetMethod("IsPlaying", Type.EmptyTypes);
                return ip != null && (bool)ip.Invoke(comm, null);
            }
            catch { return false; }
        }

        void RefPlayback()
        {
            float now = Time.realtimeSinceStartup;
            if (refCur == null)
            {
                if (refCalls.Count == 0) return;
                if (refWaitComm && RefCommentaryBusy()) { if (refWaitSince == 0f) refWaitSince = now; if (now - refWaitSince < 6f) return; }
                refWaitSince = 0f;
                refCur = refCalls.Dequeue(); refIdx = 0; refNext = now;
                Logger.LogInfo("SCOREBUG referee: " + refCur.why + " -> " + string.Join(" + ", refCur.clips.ToArray()));
            }
            if (now < refNext) return;
            if (refIdx >= refCur.clips.Count) { refCur = null; refNext = now + 0.3f; return; }
            string name = refCur.clips[refIdx++];
            if (refCur.crowd.Length > 0 && refIdx - 1 == refCur.crowdAt) { string cr = refCur.crowd; refCur.crowd = ""; SfxCrowdNow(cr); }
            object clip = RefClip(name);
            if (clip == null) return;
            float len = RefPlay(clip, name.StartsWith("pa_") ? paVol : (name.StartsWith("fn_") || name.StartsWith("ln_")) ? paVol * paNamesVol : 1f);
            refNext = now + Math.Max(0f, len + (refCur.why.StartsWith("PA ") ? paGap : (name.EndsWith("_lead") ? refLeadGap : refGap)));
        }

        object RefClip(string name)
        {
            object c;
            if (refClips.TryGetValue(name, out c)) return c;
            c = null;
            try
            {
                string path = Path.Combine(RefDirFor(name), name + ".wav");
                if (!File.Exists(path)) { Logger.LogWarning("SCOREBUG referee: missing " + path); }
                else
                {
                    if (refTAC == null) refTAC = FindType("UnityEngine.AudioClip");
                    int ch, hz; float[] data = RefReadWav(path, out ch, out hz);
                    if (data == null || refTAC == null) Logger.LogWarning("SCOREBUG referee: cannot read " + path);
                    else
                    {
                        MethodInfo cr = refTAC.GetMethod("Create", new Type[] { typeof(string), typeof(int), typeof(int), typeof(int), typeof(bool) });
                        c = cr.Invoke(null, new object[] { "ref_" + name, data.Length / ch, ch, hz, false });
                        MethodInfo sd = refTAC.GetMethod("SetData", new Type[] { typeof(float[]), typeof(int) });
                        sd.Invoke(c, new object[] { data, 0 });
                    }
                }
            }
            catch (Exception ex) { Logger.LogWarning("SCOREBUG referee: load " + name + ": " + ex.Message); c = null; }
            refClips[name] = c;
            return c;
        }

        float RefPlay(object clip, float mult)
        {
            if (refTAS == null) refTAS = FindType("UnityEngine.AudioSource");
            if (refSrc == null)
            {
                GameObject go = new GameObject("SB_Referee");
                refSrc = go.AddComponent(refTAS);
                PropertyInfo sb = refTAS.GetProperty("spatialBlend"); if (sb != null) sb.SetValue(refSrc, 0f, null);
                PropertyInfo pa = refTAS.GetProperty("playOnAwake"); if (pa != null) pa.SetValue(refSrc, false, null);
                refAliveNext = 0f; refFxDirty = true; try { RefApplyFx(); refFxDirty = false; } catch (Exception ex) { Logger.LogWarning("SCOREBUG referee fx: " + ex.Message); }
            }
            MethodInfo po = refTAS.GetMethod("PlayOneShot", new Type[] { refTAC ?? FindType("UnityEngine.AudioClip"), typeof(float) });
            po.Invoke(refSrc, new object[] { clip, Math.Max(0f, refVol * mult) });
            PropertyInfo lp = (refTAC ?? FindType("UnityEngine.AudioClip")).GetProperty("length");
            return lp == null ? 1f : Convert.ToSingle(lp.GetValue(clip, null));
        }

        // 8/16/24/32-bit PCM and 32-bit float WAV -> interleaved floats
        static float[] RefReadWav(string path, out int channels, out int rate)
        {
            byte[] b = File.ReadAllBytes(path); channels = 1; rate = 44100;
            if (b.Length < 44 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F') return null;
            int p = 12, dataPos = -1, dataLen = 0, bits = 16; int fmt = 1;
            while (p + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, p, 4); int sz = BitConverter.ToInt32(b, p + 4); int body = p + 8;
                if (id == "fmt ")
                {
                    fmt = BitConverter.ToUInt16(b, body); channels = BitConverter.ToUInt16(b, body + 2); rate = BitConverter.ToInt32(b, body + 4); bits = BitConverter.ToUInt16(b, body + 14);
                    if (fmt == 0xFFFE && sz >= 26) fmt = BitConverter.ToUInt16(b, body + 24);
                }
                else if (id == "data") { dataPos = body; dataLen = Math.Min(sz < 0 ? b.Length : sz, b.Length - body); break; }
                p = body + sz + (sz & 1);
            }
            if (dataPos < 0 || channels < 1) return null;
            int bytes = bits / 8; if (bytes < 1) return null;
            int n = dataLen / bytes / channels * channels;
            float[] f = new float[n];
            for (int i = 0; i < n; i++)
            {
                int o = dataPos + i * bytes;
                if (fmt == 3 && bits == 32) f[i] = BitConverter.ToSingle(b, o);
                else if (bits == 16) f[i] = BitConverter.ToInt16(b, o) / 32768f;
                else if (bits == 24) { int v = b[o] | (b[o + 1] << 8) | (b[o + 2] << 16); if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000); f[i] = v / 8388608f; }
                else if (bits == 32) f[i] = BitConverter.ToInt32(b, o) / 2147483648f;
                else if (bits == 8) f[i] = (b[o] - 128) / 128f;
                else return null;
            }
            return f;
        }

        void Awake()
        {
            selfInst = this;
            dir = Path.Combine(Path.Combine(Paths.GameRootPath, "Mods"), "ScoreBug");
            cfgPath = Path.Combine(dir, "scorebug.txt");
            hierPath = Path.Combine(dir, "hierarchy.txt");
            try { Directory.CreateDirectory(dir); } catch { }
            if (!File.Exists(cfgPath)) WriteDefaultConfig();
            Logger.LogInfo("SCOREBUG awake. Folder: " + dir);
            try { RefEnsureConfig(); } catch { }
            try { PaEnsureConfig(); } catch { }
            try { RefInsertAfter("zz_none", "penalty_first_down_fix", "1", "1 = a penalty that moves the ball exactly onto (or past) the line to gain gives a new 1st & 10 instead of \"1st & inches\"; 0 = leave the game as it is (needs a full restart of the game to change)"); } catch { }
            try { RefInsertAfter("zz_none", "kick_power_floor", "0", "kicking: the lowest kick power you can get, 0-100 (the meter sweeps 0-100; 0 = off, 50 = a kick can never be weaker than half the meter). Applies to every kick that uses the kick meter"); RefInsertAfter("kick_power_floor", "kick_angle_floor", "0", "kicking: the lowest kick height angle in degrees (the game allows 20 to 60, default start 50; 0 = off, 40 = the kick can never be flatter than 40)"); } catch { }
            try { HookKick(); } catch (Exception e) { Logger.LogWarning("SCOREBUG kick floor hook failed: " + e.Message); }
            try { HookAnnouncerDiag(); } catch (Exception e) { Logger.LogWarning("SCOREBUG announcer diag hook failed: " + e.Message); }
            try { HookPenFix(); } catch (Exception e) { Logger.LogWarning("SCOREBUG penalty fix hook failed: " + e.Message); }
            try { HookPlayLog(); } catch (Exception e) { Logger.LogWarning("SCOREBUG playlog hook failed: " + e.Message); }
            try { HookCamera(); } catch (Exception e) { Logger.LogWarning("SCOREBUG camera hook failed: " + e.Message); }
            try { HookCatch(); } catch (Exception e) { Logger.LogWarning("SCOREBUG catch hook failed: " + e.Message); }
            try { HookCrowd(); } catch (Exception e) { Logger.LogWarning("SCOREBUG crowd hook failed: " + e.Message); }
            try
            {
                // re-apply object changes right before the UI is drawn, after the game's own scripts have run
                Type ct = FindType("UnityEngine.Canvas");
                EventInfo ev = ct == null ? null : ct.GetEvent("willRenderCanvases", BindingFlags.Public | BindingFlags.Static);
                MethodInfo mi = typeof(ScoreBug).GetMethod("OnWillRender", BindingFlags.NonPublic | BindingFlags.Instance);
                if (ev != null && mi != null) { ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, this, mi)); Logger.LogInfo("SCOREBUG render hook on"); }
            }
            catch (Exception ex) { Logger.LogWarning("SCOREBUG render hook failed: " + ex.Message); }
        }

        void OnWillRender()
        {
            if (mgr == null || !enabledCfg) return;
            try { if (byPath.Count > 0) ApplyObjMods(true); } catch { }
        }

        static void WriteDefaultConfig()
        {
            string t =
"# Score Bug settings. Lines starting with # are ignored. Save the file and the game picks it up within a second.\r\n" +
"# enabled 1\r\n" +
"# scale 1.0                  size of the whole bar (1.0 = normal)\r\n" +
"# ui_scale 1.0               ONE size for the whole scorebug: bar plus the stat / injury / penalty / yards bars built into it (1.0 = normal; multiplies scale). The ticker and the accept-decline panel are NOT scaled\r\n" +
"# offset 0 0                 move the whole bar: x y (positive = right / up)\r\n" +
"# panel_alpha 0.78           how solid the team panels are (0 = invisible, 1 = solid)\r\n" +
"# home_color #1B3A8C         panel colour for the home side (hex or 'r g b'); 'team' = use the team colour\r\n" +
"# away_color #0B3D2E         same for the away side\r\n" +
"# text_color #FFFFFF         colour of all text on the bar\r\n" +
"# score_color #FFD700        colour of the two scores only\r\n" +
"# clock_color #FFFFFF        colour of the game clock / play clock\r\n" +
"# dd_color #FFFFFF           colour of the down & distance\r\n" +
"# text_scale 1.0             size of all text\r\n" +
"# score_scale 1.0            extra size for the scores only\r\n" +
"# clock_scale 1.0            extra size for the clocks only\r\n" +
"# font SomeFontName          swap the font of ALL bar text; the list of names is in hierarchy.txt\r\n" +
"# font_names / font_scores / font_clock / font_dd   same, for just team names / scores / quarter+clocks / down&distance+yardline\r\n" +
"# hide logos timeouts possession fieldarrow yardline quarter clock down teamnames scores yardsgained\r\n" +
"# hide_object NAME, NAME     hide pieces by name from hierarchy.txt (or by path: 'Away Team/Score Value'; '/Background' = only the one directly under the bar)\r\n" +
"# move NAME dx dy            slide one piece (and everything inside it); positive = right / up\r\n" +
"# scale_obj NAME 0.8         resize one piece\r\n" +
"# width NAME 270             set the width of a piece (e.g. a team box); things inside stretch or stay where they are anchored\r\n" +
"# panel PARENT l b r t #RRGGBBAA   add a coloured box inside PARENT, stretched past its edges by l/b/r/t (goes behind its text)\r\n" +
"# nosprite NAME, NAME        make a panel a flat solid colour (removes its textured/gradient image)\r\n" +
"# pc_box 1                   play clock in a box: yellow on black normally, white on red when low. Options: pc_warn 5, pc_pad 6, pc_top_gap 2 (box top this many units under the ball-spot digits; off = leave it), pc_normal_bg, pc_normal_text, pc_warn_bg, pc_warn_text\r\n" +
"# color_obj NAME #RRGGBB     recolour one piece (works on panels and text; add AA at the end for transparency)\r\n";
            try { File.WriteAllText(cfgPath, t); } catch { }
        }

        // ---------------------------------------------------------------- config
        void LoadConfig()
        {
            enabledCfg = true; scale = 1f; uiScale = 1f; textScale = 1f; scoreScale = 1f; clockScale = 1f; panelAlpha = -1f; offX = offY = 0f;
            homeC = awayC = textC = scoreC = clockC = ddC = null; fontName = fontNames = fontScores = fontClock = fontDd = "";
            hide.Clear(); hideObjects.Clear(); objMods.Clear(); uiNamesDone = false; uiAnyDone = false; panelSpecs.Clear(); panelsDirty = true; pcBox = false; pcWarn = 5f; pcPad = 6f; pcTopGap = 2f; testOn = false; quarterProper = false; yardsShort = false; dumpUiPending = false; dumpTypes = "";
            tickerOn = false; barLift = 0f; tkHeight = 34f; tkBottom = 0f; tkSpeed = 100f; tkFont = 22f; tkLabelW = 190f; tkGap = 110f; tkMargin = 0f; tkAlways = false; tkSep = "\u2022"; tkFontName = "Redzone-BoldSemiCond SDF"; tkBg = new Color(0.04f, 0.06f, 0.09f, 0.96f); tkText = new Color(1f, 1f, 1f, 1f); tkAccent = new Color(1f, 0.82f, 0.12f, 1f); tkDirty = true; tkPaged = true; tkHold = 5f; tkEdge = 1.5f; tkHeight2 = 64f; tkSep2 = "|"; tkFont1 = -1f; tkBoxSize = -1f; tkBox = new Color(0.085f, 0.115f, 0.16f, 1f);
            pcNormalBg = new Color(0f, 0f, 0f, 0.9f); pcNormalText = new Color(1f, 0.85f, 0.1f, 1f); pcWarnBg = new Color(0.84f, 0.1f, 0.14f, 1f); pcWarnText = new Color(1f, 1f, 1f, 1f);
            paNames = true; paNamesLog = true; scoreSetReq = ""; paFnCfg = ""; paLnCfg = ""; paOn = true; paHype = true; paNumbers = true; paHypeMin = 8f; paBigPlay = 20f; paWait = 6f; paFolderCfg = ""; paVol = 1f; paNamesVol = 1f; paHurrySetup = false; paCutOld = true; paCatchProbe = false; paYardLabels = true; paHurry = true; paHurryYards = false; paGap = -0.1f; paSetupOn = true;
            sfxAwayBig = "negative"; sfxAwayBigYards = -1f; sfxAwayBigAir = -1f; refOn = true; refVol = 1f; refGap = 0f; refLeadGap = -0.08f; refWaitComm = false; refFx = true; refReverb = "Arena"; refRevMix = 1f; refRevDecayMs = 0f; refEchoMs = 140f; refEchoMix = 0.3f; refEchoFb = 40f; refResDist = true; refYards = false; refLp = 4200f; refHp = 280f; refDist = 0f; refFolderCfg = ""; refFxDirty = true; pfdFix = true; kmPowFloor = 0f; kmAngFloor = 0f; musOn = true; musVol = 0.35f; musFadeOut = 2f; musFadeIn = 0f; musDelay = 2f; refEndDelay = 2f; musTdDelay = 0f; musHomeTdOnly = true; musFadeDelay = 2f; musTdSong = ""; musTdOnly = true; musRescan = true; musHp = 0f; musLp = 0f; musDist = 0f; musFxDirty = true; musFolderCfg = ""; musResume = false; musReverb = ""; musRevMix = -1f; musRevDecay = -1f; musEchoMs = -1f; musEchoMix = -1f; musEchoFb = -1f; musFxDirty = true; sfxOn = true; sfxVol = 0.5f; sfxFolderCfg = ""; sfxReverb = ""; sfxRevMix = sfxRevDecay = sfxEchoMs = sfxEchoMix = sfxEchoFb = -1f; sfxHp = sfxLp = sfxDist = 0f; sfxWhistle = sfxTd = sfxBell = sfxHomeTdOnly = true; sfxWhistleTd = true; sfxWhistleDelay = 0.3f; sfxTdDelay = 0.5f; sfxBellDelay = 0.3f; sfxBellFade = 0.8f; sfxFileCfg.Clear(); sfxPitchCfg.Clear(); sfxCrowd = true; sfxCrowdPlays = true; sfxCrowdInc = true; sfxCrowdDelay = 0f; sfxAwayTdBoo = "native"; anMap.Clear(); anSkip.Clear();
            string[] lines;
            try { lines = File.ReadAllLines(cfgPath); } catch { return; }
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int sp = line.IndexOfAny(new[] { ' ', '\t', '=' });
                if (sp < 0) continue;
                string key = line.Substring(0, sp).ToLowerInvariant();
                string val = line.Substring(sp + 1).Trim();
                // trailing comments: only if separated by two spaces and a '#'
                int tc = val.IndexOf("  #", StringComparison.Ordinal);
                if (tc > 0) val = val.Substring(0, tc).Trim();
                switch (key)
                {
                    case "enabled": enabledCfg = val != "0"; break;
                    case "scale": scale = F(val, 1f); break;
                    case "ui_scale": uiScale = Mathf.Clamp(F(val, 1f), 0.3f, 3f); break;      // global size of the bar and the popup bars inside it (not the ticker or the accept/decline panel)
                    case "offset": { string[] p = val.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length >= 2) { offX = F(p[0], 0f); offY = F(p[1], 0f); } break; }
                    case "panel_alpha": panelAlpha = F(val, -1f); break;
                    case "home_color": homeC = ParseColor(val); break;
                    case "away_color": awayC = ParseColor(val); break;
                    case "text_color": textC = ParseColor(val); break;
                    case "score_color": scoreC = ParseColor(val); break;
                    case "clock_color": clockC = ParseColor(val); break;
                    case "dd_color": ddC = ParseColor(val); break;
                    case "text_scale": textScale = F(val, 1f); break;
                    case "score_scale": scoreScale = F(val, 1f); break;
                    case "clock_scale": clockScale = F(val, 1f); break;
                    case "font": fontName = val; break;
                    case "font_names": fontNames = val; break;
                    case "font_scores": fontScores = val; break;
                    case "font_clock": fontClock = val; break;
                    case "font_dd": fontDd = val; break;
                    case "hide": foreach (string h in val.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries)) hide.Add(h.ToLowerInvariant()); break;
                    case "hide_object": foreach (string h in val.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) Mod(h.Trim()).hide = true; break;
                    case "nosprite": foreach (string h in val.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) Mod(h.Trim()).noSprite = true; break;
                    case "panel": case "panel_above": { string[] p = val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length >= 6) { PanelSpec ps = new PanelSpec(); ps.above = key == "panel_above"; ps.parent = string.Join(" ", p, 0, p.Length - 5).Trim().ToLowerInvariant(); ps.l = F(p[p.Length - 5], 0f); ps.b = F(p[p.Length - 4], 0f); ps.r = F(p[p.Length - 3], 0f); ps.t = F(p[p.Length - 2], 0f); Color? c = ParseColor(p[p.Length - 1]); ps.col = c.HasValue ? new Color(c.Value.r, c.Value.g, c.Value.b, c.Value.a >= 0f ? c.Value.a : 1f) : new Color(0, 0, 0, 1); panelSpecs.Add(ps); } break; }
                    case "pc_box": pcBox = val != "0" && val.ToLowerInvariant() != "off"; break;
                    case "test_score": { string[] p = val.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length >= 2) { testOn = true; testAway = p[0]; testHome = p[1]; } break; }
                    case "quarter_case": quarterProper = val.Trim().ToLowerInvariant() == "proper"; break;
                    case "yards_short": yardsShort = val.Trim() != "0"; break;
                    case "font_obj": { int eq = val.IndexOf('='); if (eq > 0) { string nm = val.Substring(0, eq).Trim(); string fn = val.Substring(eq + 1).Trim(); if (nm.Length > 0 && fn.Length > 0) Mod(nm).fontName = fn; } break; }
                    case "ticker": tickerOn = val.Trim() != "0" && val.Trim().ToLowerInvariant() != "off"; break;
                    case "ticker_height": tkHeight = F(val, 34f); break;
                    case "ticker_bottom": tkBottom = F(val, 0f); break;
                    case "ticker_speed": tkSpeed = F(val, 100f); break;
                    case "ticker_size": tkFont = F(val, 22f); break;
                    case "ticker_label_w": tkLabelW = F(val, 190f); break;
                    case "ticker_gap": tkGap = F(val, 110f); break;
                    case "ticker_margin": tkMargin = F(val, 0f); break;
                    case "ticker_always": tkAlways = val.Trim() != "0"; break;
                    case "ticker_mode": tkPaged = val.Trim().ToLowerInvariant() != "continuous"; break;
                    case "ticker_hold": tkHold = F(val, 5f); break;
                    case "ticker_edge": tkEdge = F(val, 1.5f); break;
                    case "score_outline": scOutline = F(val, 1.5f); break;
                    case "popup_outline": ppOutline = F(val, 2f); break;
                    case "score_outline_color": { Color? oc = ParseColor(val); if (oc.HasValue) scOutlineCol = new Color(oc.Value.r, oc.Value.g, oc.Value.b, 1f); break; }
                    case "ticker_fit": tkFit = val.Trim() != "0"; break;
                    case "ticker_fit_k": tkFitK = F(val, 1.6f); break;
                    case "ticker_height2": tkHeight2 = F(val, 64f); break;
                    case "ticker_box_size": tkBoxSize = F(val, -1f); break;
                    case "ticker_size1": tkFont1 = F(val, -1f); break;
                    case "ticker_sep2": tkSep2 = val.Length > 0 ? val : "|"; break;
                    case "ticker_box": { Color? c = ParseColor(val); if (c.HasValue) tkBox = new Color(c.Value.r, c.Value.g, c.Value.b, 1f); break; }
                    case "ticker_sep": tkSep = val.Length > 0 ? val : "\u2022"; break;
                    case "ticker_font": tkFontName = val.Trim(); break;
                    case "ticker_bg": { Color? c = ParseColor(val); if (c.HasValue) tkBg = new Color(c.Value.r, c.Value.g, c.Value.b, c.Value.a >= 0f ? c.Value.a : 1f); break; }
                    case "ticker_text": { Color? c = ParseColor(val); if (c.HasValue) tkText = new Color(c.Value.r, c.Value.g, c.Value.b, 1f); break; }
                    case "ticker_accent": { Color? c = ParseColor(val); if (c.HasValue) tkAccent = new Color(c.Value.r, c.Value.g, c.Value.b, 1f); break; }
                    case "bar_lift": barLift = F(val, 0f); break;
                    case "statbar": sbOn = val.Trim() != "0"; break;
                    case "statbar_lineup": sbLuOn = val.Trim() != "0"; break;
                    case "statbar_penalty": sbPenOn = val.Trim() != "0"; break;
                    case "prevplay": ppOn = val.Trim() != "0"; break;
                    case "prevplay_dx": ppDx = F(val, 0f); break;
                    case "prevplay_dy": ppDy = val.Trim().ToLowerInvariant() == "auto" ? float.NaN : F(val, 330f); break;
                    case "prevplay_scale": ppScale = F(val, 1f); break;
                    case "statbar_quarter": qbOn = val.Trim() != "0"; break;
                    case "referee": refOn = val.Trim() != "0"; break;
                    case "referee_test": refTestPending = val.Trim(); break;
                    case "pa": paOn = val.Trim() != "0"; break;
                    case "pa_hype": paHype = val.Trim() != "0"; break;
                    case "pa_numbers": paNumbers = val.Trim() != "0"; break;
                    case "pa_hype_min_gain": paHypeMin = F(val, 8f); break;
                    case "pa_big_play": paBigPlay = F(val, 20f); break;
                    case "pa_wait": paWait = F(val, 6f); break;
                    case "pa_setup": paSetupOn = val.Trim() != "0"; break;
                    case "pa_folder": paFolderCfg = val.Trim().Trim('"'); break;
                    case "pa_names": paNames = val.Trim() != "0"; break;
                    case "pa_names_log": paNamesLog = val.Trim() != "0"; break;
                    case "pa_first_names_folder": paFnCfg = val.Trim().Trim('"'); break;
                    case "pa_last_names_folder": paLnCfg = val.Trim().Trim('"'); break;
                    case "pa_volume": paVol = F(val, 1f); break;
                    case "pa_names_vol": paNamesVol = F(val, 1f); break;
                    case "pa_punt_plain_at": paPuntPlainAt = val.Trim() != "0"; break;      // 1 = pa_punt_downed / pa_punt_out_of_bounds end with "at the", so the yard line number follows them when there is no pa_punt_downed_at clip
                    case "pa_yard_labels": paYardLabels = val.Trim() != "0"; break;        // 0 = no "yards" / "yard line" words after numbers
                    case "pa_cut_previous": paCutOld = val.Trim() != "0"; break;           // setup / formation calls cut off the previous play's call
                    case "pa_catch_probe": paCatchProbe = val.Trim() != "0"; break;
                    case "pa_hurry_setup": paHurrySetup = val.Trim() != "0"; break;        // 1 = still say down and distance in hurry-up (default 0: skipped)
                    case "pa_hurry": paHurry = val.Trim() != "0"; break;                  // short calls while the offense is in hurry-up
                    case "pa_hurry_yards": paHurryYards = val.Trim() != "0"; break;       // 1 = still say the yardage in hurry-up
                    case "pa_gap": paGap = F(val, -0.1f); break;
                    case "celeb": celebOn = val.Trim() == "1"; break;
                    case "celeb_teams": celebTeams = val.Trim().ToLowerInvariant(); break;
                    case "sideline": sideOn = val.Trim() != "0"; break;
                    case "sideline_idle": sideIdle = val.Trim() != "0"; break;
                    case "sideline_celeb": sideCeleb = val.Trim() != "0"; break;
                    case "sideline_celeb_seconds": { float sv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out sv)) sideCelebSecs = Mathf.Clamp(sv, 2f, 30f); } break;
                    case "sideline_exp": sideExp = val.Trim() != "0"; break;
                    case "sideline_diag": sideDiag = val.Trim() != "0"; sideScanAt = 0; break;
                    case "celeb_seconds": { float hv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out hv)) celebHold = Mathf.Clamp(hv, 0f, 60f); } break;
                    case "ui_index_idle_seconds": { float iv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out iv)) uiIdleSec = Mathf.Clamp(iv, 1f, 600f); } break;
                    case "ui_index_seconds": { float uv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out uv)) uiIndexSec = Mathf.Clamp(uv, 0.5f, 60f); } break;
                    case "music_clip_log": musClipLog = val.Trim() != "0"; break;
                    case "amc_throttle_ui": { int v; if (int.TryParse(val.Trim(), out v)) amcThrottle = Math.Max(0, Math.Min(60, v)); break; }
                    case "gfx_shadow_cascades": { int v; if (int.TryParse(val.Trim(), out v)) gfxWant["shadowCascadeCount"] = v < 0 ? -1f : Math.Max(1, Math.Min(4, v)); gfxNext = 0f; break; }
                    case "gfx_shadow_distance": { float v; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) gfxWant["shadowDistance"] = v < 0 ? -1f : Math.Max(5f, Math.Min(500f, v)); gfxNext = 0f; break; }
                    case "gfx_soft_shadows": { int v; if (int.TryParse(val.Trim(), out v)) gfxWant["supportsSoftShadows"] = v < 0 ? -1f : (v != 0 ? 1f : 0f); gfxNext = 0f; break; }
                    case "gfx_shadow_res": { int v; if (int.TryParse(val.Trim(), out v)) gfxWant["mainLightShadowmapResolution"] = v < 0 ? -1f : Math.Max(256, Math.Min(8192, v)); gfxNext = 0f; break; }
                    case "gfx_render_scale": { float v; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) gfxWant["renderScale"] = v < 0 ? -1f : Math.Max(0.5f, Math.Min(1.5f, v)); gfxNext = 0f; break; }
                    case "gfx_extra_lights": { int v; if (int.TryParse(val.Trim(), out v)) gfxWant["maxAdditionalLightsCount"] = v < 0 ? -1f : Math.Max(0, Math.Min(8, v)); gfxNext = 0f; break; }
                    case "perf_log": perfOn = val.Trim() != "0"; perfAmc = val.Trim() == "2" || val.Trim() == "3"; perfDeep = val.Trim() == "3"; perfStart = -1f; break;
                    case "perf_seconds": { float pv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out pv)) perfWindow = Mathf.Clamp(pv, 2f, 120f); } break;
                    case "celeb_scorer_delay": { float sv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out sv)) celebScorerDelay = Mathf.Clamp(sv, 0f, 10f); } break;
                    case "celeb_gather_anim": { float av; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out av)) celebAnimK = Mathf.Clamp(av, 0.1f, 2f); } break;
                    case "celeb_end_with_scorer": celebEndWithScorer = val.Trim() != "0"; break;
                    case "micd": micdOn = val.Trim() != "0"; break;
                    case "micd_chance": micdChance = Mathf.Clamp01(F(val, 0.6f)); break;
                    case "micd_volume": micdVol = Mathf.Clamp01(F(val, 0.6f)); break;
                    case "micd_delay": micdDelay = Mathf.Clamp(F(val, 0.7f), 0f, 10f); break;
                    case "micd_gap": micdGap = Mathf.Clamp(F(val, 10f), 0f, 120f); break;
                    case "micd_fx": micdFx = val.Trim() != "0"; break;
                    case "music_restart": { string rv = val.Trim(); if (musRestartSeen != null && rv != musRestartSeen) musRestartPending = true; musRestartSeen = rv; } break;
                    case "celeb_per_player": celebPerPlayer = val.Trim() != "0"; break;
                    case "celeb_scorer_pin": celebScorerPin = val.Trim() != "0"; break;
                    case "celeb_scorer_wait": celebScorerWait = val.Trim() != "0"; break;
                    case "celeb_scorer_min": { float sv2; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out sv2)) celebScorerMin = Mathf.Clamp(sv2, 0f, 60f); } break;
                    case "celeb_anim_scale": { float sv3; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out sv3)) celebAnimScale = Mathf.Clamp(sv3, 0.1f, 4f); } break;
                    case "celeb_path_log": celebPathLog = val.Trim() != "0"; break;
                    case "celeb_speed_log": celebSpeedLog = val.Trim() != "0"; break;
                    case "td_delay": { float tv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out tv)) tdDelay = Mathf.Clamp(tv, 0f, 60f); } break;
                    case "celeb_end_at_snap": npEnd = val.Trim() != "0"; break;
                    case "cam_anchor_speed": { float v; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) camAnchorSpeed = Math.Max(0.05f, Math.Min(4f, v)); break; }
                    case "cam_anchor_speed_air": { float v; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) camAnchorSpeedAir = Math.Max(0.05f, Math.Min(4f, v)); break; }
                    case "cam_anchor_height": { float v; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) camAnchorHeight = v; break; }
                    case "cam_anchor_zoom": { float v; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) camAnchorZoom = v; break; }
                    case "cam_anchor_fov_min": { float v; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) camAnchorFovMin = Math.Max(2f, Math.Min(40f, v)); break; }
                    case "cam_anchor_pitch_ball": camPitchBall = val.Trim() != "0" && val.Trim().ToLower() != "off"; break;
                    case "cam_anchor_pitch": { float v; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) camAnchorPitch = v; break; }
                    case "cam_anchor_air_blend": { float v; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) camAirBlend = Math.Max(0f, Math.Min(3f, v)); break; }
                    case "cam_anchor_kick_lock": camKickLock = val.Trim() != "0" && val.Trim().ToLower() != "off"; break;
                    case "cam_anchor_air_lock": camAirLock = val.Trim() != "0" && val.Trim().ToLower() != "off"; break;
                    case "cam_anchor_presnap": camPreSnap = val.Trim() != "0" && val.Trim().ToLower() != "off"; break;
                    case "cam_anchor_snap": camSnap = val.Trim() != "0" && val.Trim().ToLower() != "off"; break;
                    case "cam_anchor_lock": camLock = val.Trim() != "0" && val.Trim().ToLower() != "off"; camLatchX = float.NaN; break;
                    case "cam_anchor_dist": camLockDist = Math.Max(0f, F(val, 0f)); break;
                    case "cam_fg_behind": camFgBehind = val.Trim() != "0" && val.Trim().ToLower() != "off"; camFgMode = false; camFgAimSet = false; break;
                    case "cam_fg_follow": camFgFollow = val.Trim() != "0" && val.Trim().ToLower() != "off"; break;
                    case "cam_fg_follow_speed": camFgFollowSpeed = F(val, 5f); break;
                    case "cam_fg_back": camFgBack = F(val, 7f); break;
                    case "cam_fg_height": camFgHeight = F(val, 4f); break;
                    case "cam_fg_zoom": camFgZoom = Math.Max(5f, F(val, 30f)); break;
                    case "cam_fg_x": camFgX = F(val, 0f); break;
                    case "cam_fg_end": camFgEnd = F(val, 28.8f); break;
                    case "cam_anchor_back": { float v; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) camAnchorBack = v; break; }
                    case "cam_anchor_50": camAnchor = val.Trim() != "0" && val.Trim().ToLower() != "off"; camAx = 0; camVoteX = 0; camVoteZ = 0; camApplyLogs = 0; break;
                    case "celeb_end_put_huddle": npPut = val.Trim() != "0"; break;
                    case "td_delay_hook": tdHook = val.Trim(); break;
                    case "celeb_start_wait": { float wv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out wv)) celebStartWait = Mathf.Clamp(wv, 0f, 15f); } break;
                    case "celeb_gather_ai": case "celeb_huddle_slot": celebHuddleSlot = val.Trim() != "0"; break;   // one combined mode: both keys mean the same thing
                    case "celeb_ring_free": celebRingFree = val.Trim() != "0"; break;
                    case "celeb_anim_sync": celebAnimSync = val.Trim() != "0"; break;
                    case "celeb_loops": { int lv; if (int.TryParse(val.Trim(), out lv)) { celebLoopsMin = Mathf.Clamp(lv, 1, 10); if (celebLoopsMax < celebLoopsMin) celebLoopsMax = celebLoopsMin; } } break;
                    case "celeb_loops_max": { int lv; if (int.TryParse(val.Trim(), out lv)) celebLoopsMax = Mathf.Clamp(lv, celebLoopsMin, 10); } break;
                    case "set_score": scoreSetReq = val.Trim(); break;
                    case "celeb_stop_at_huddle": celebHuddleStop = val.Trim() != "0"; break;      // 1 = all celebrations end the moment the huddle breaks for the next play
                    case "celeb_camera_focus": celebFocusOn = val.Trim() != "0"; break;      // 1 = the after-play camera / popup always goes to the player who made the turnover or scored
                    case "celeb_turnover_delay": celebTurnDelay = F(val, 3f); break;     // seconds after a turnover before everyone else celebrates (0 = at once, -1 = never; only the ball holder then)
                    case "celeb_hold_ai": celebHoldAi = val.Trim() != "0"; break;
                    case "celeb_gather": celebGatherOn = val.Trim() != "0"; break;
                    case "celeb_gather_radius": { float gv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gv)) celebGatherRadius = Mathf.Clamp(gv, 0.1f, 15f); } break;
                    case "celeb_gather_stagger": { float gv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gv)) celebGatherStagger = Mathf.Clamp(gv, 0f, 10f); } break;
                    case "celeb_gather_speed": { float gv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gv)) celebGatherSpeed = Mathf.Clamp(gv, 0.3f, 12f); } break;
                    case "celeb_gather_seconds": { float gv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gv)) celebGatherMax = Mathf.Clamp(gv, 0f, 60f); } break;
                    case "celeb_gather_test": celebGatherTest = val.Trim(); if (celebGatherTest.Length == 0) celebGatherTest = "auto"; break;
                    case "celeb_params_log": celebParamsLog = val.Trim() != "0"; celebParamsCount = 0; break;
                    case "bar_pin": barPin = val.Trim() != "0"; break;
                    case "bar_bottom_px": { float bv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out bv)) barBottomPx = bv; } break;
                    case "bar_force_overlay": barForceOverlay = val.Trim() != "0"; forceTries = 0; break;
                    case "bar_pin_x": { float bv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out bv)) barPinX = bv; } break;
                    case "bar_pin_y": { float bv; if (float.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out bv)) barPinY = bv; } break;
                    case "celeb_force": celebForce = val.Trim() != "0"; break;
                    case "celeb_log": celebLog = val.Trim() != "0"; break;
                    case "celeb_team_category": celebTeamCat = val.Trim(); break;
                    case "celeb_team_event": celebTeamEv = val.Trim(); break;
                    case "celeb_test": celebTestPending = val.Trim(); break;
                    case "pa_test": paTestPending = val.Trim(); break;
                    case "referee_fx": refFx = val.Trim() != "0"; refFxDirty = true; break;
                    case "referee_reverb": refReverb = val.Trim(); refFxDirty = true; musFxDirty = true; break;
                    case "referee_reverb_decay_ms": refRevDecayMs = F(val, 0f); refFxDirty = true; break;
                    case "referee_reverb_mix": refRevMix = F(val, 1f); refFxDirty = true; break;
                    case "referee_echo_ms": refEchoMs = F(val, 140f); refFxDirty = true; break;
                    case "kick_power_floor": kmPowFloor = Mathf.Clamp(F(val, 0f), 0f, 100f); break;
                    case "kick_angle_floor": kmAngFloor = Mathf.Clamp(F(val, 0f), 0f, 60f); break;
                    case "penalty_first_down_fix": pfdFix = val.Trim() != "0"; break;
                    case "referee_yards": refYards = val.Trim() != "0"; break;
                    case "referee_result_distance": refResDist = val.Trim() != "0"; break;
                    case "referee_echo_feedback": refEchoFb = F(val, 40f); refFxDirty = true; break;
                    case "referee_echo_mix": refEchoMix = F(val, 0.3f); refFxDirty = true; break;
                    case "referee_lowpass": refLp = F(val, 4200f); refFxDirty = true; break;
                    case "referee_highpass": refHp = F(val, 280f); refFxDirty = true; break;
                    case "referee_distortion": refDist = F(val, 0f); refFxDirty = true; break;
                    case "referee_lead_gap": refLeadGap = F(val, -0.08f); break;
                    case "referee_volume": refVol = F(val, 1f); break;
                    case "referee_gap": refGap = F(val, 0f); break;
                    case "referee_folder": refFolderCfg = val.Trim(); break;
                    case "referee_wait_commentary": refWaitComm = val.Trim() != "0"; break;
                    case "hide_personnel": hidePersonnel = val.Trim() != "0"; break;
                    case "statbar_injury": sbInjOn = val.Trim() != "0"; break;
                    case "statbar_drive_hide": sbHideTurnover = val.Trim() != "0"; break;
                    case "statbar_drive_flip": sbDriveFlip = val.Trim() != "0"; break;
                    case "statbar_penalty_detail": sbPenDetail = val.Trim() != "0"; break;
                    case "statbar_penalty_panel": sbPenMove = val.Trim() != "0"; break;
                    case "statbar_penalty_panel_y": sbPenY = F(val, 160f); break;
                    case "statbar_h": sbH = F(val, 40f); break;
                    case "statbar_size": sbSize = F(val, 22f); break;
                    case "statbar_gap": sbGap = F(val, 0f); break;
                    case "statbar_hold": sbHold = F(val, 4f); break;
                    case "statbar_anim": sbAnim = F(val, 0.28f); break;
                    case "experts": xOn = val.Trim() != "0"; break;
                    case "experts_count": xCount = (int)F(val, 0f); break;
                    case "dump_ui": dumpUiPending = val.Trim() != "0"; break;
                    case "dump_type": dumpTypes = val.Trim(); break;
                    case "find_types": findTypes = val.Trim(); break;
                    case "find_members": findMembers = val.Trim(); break;
                    case "flag_trace": ftPending = true; break;
                    case "music": musOn = val.Trim() != "0"; break;
                    case "sfx": sfxOn = val.Trim() != "0"; break;
                    case "sfx_volume": sfxVol = Mathf.Clamp01(F(val, 0.5f)); break;
                    case "sfx_folder": sfxFolderCfg = val.Trim().Trim('"'); break;
                    case "sfx_reverb": sfxReverb = val.Trim(); break;
                    case "sfx_reverb_mix": sfxRevMix = F(val, -1f); break;
                    case "sfx_reverb_decay_ms": sfxRevDecay = F(val, -1f); break;
                    case "sfx_echo_ms": sfxEchoMs = F(val, -1f); break;
                    case "sfx_echo_mix": sfxEchoMix = F(val, -1f); break;
                    case "sfx_echo_feedback": sfxEchoFb = F(val, -1f); break;
                    case "sfx_highpass": sfxHp = F(val, 0f); break;
                    case "sfx_lowpass": sfxLp = F(val, 0f); break;
                    case "sfx_distortion": sfxDist = F(val, 0f); break;
                    case "sfx_whistle": sfxWhistle = val.Trim() != "0"; break;
                    case "sfx_whistle_delay": sfxWhistleDelay = F(val, 0.3f); break;
                    case "sfx_whistle_touchdown": sfxWhistleTd = val.Trim() == "1"; break;
                    case "sfx_touchdown": sfxTd = val.Trim() != "0"; break;
                    case "sfx_touchdown_delay": sfxTdDelay = F(val, 0.5f); break;
                    case "sfx_home_touchdown_only": sfxHomeTdOnly = val.Trim() != "0"; break;
                    case "sfx_third_down": sfxBell = val.Trim() != "0"; break;
                    case "sfx_third_down_delay": sfxBellDelay = F(val, 0.3f); break;
                    case "sfx_crowd": sfxCrowd = val.Trim() != "0"; break;
                    case "sfx_crowd_cheer_file": sfxFileCfg["crowd_cheer"] = val.Trim().Trim('"'); break;
                    case "sfx_crowd_negative_file": sfxFileCfg["crowd_negative"] = val.Trim().Trim('"'); break;
                    case "sfx_crowd_positive_file": sfxFileCfg["crowd_positive"] = val.Trim().Trim('"'); break;
                    case "sfx_crowd_cheer_pitch": sfxPitchCfg["crowd_cheer"] = F(val, 0f); break;
                    case "sfx_crowd_negative_pitch": sfxPitchCfg["crowd_negative"] = F(val, 0f); break;
                    case "sfx_crowd_positive_pitch": sfxPitchCfg["crowd_positive"] = F(val, 0f); break;
                    case "sfx_crowd_incomplete": sfxCrowdInc = val.Trim() != "0"; break;
                    case "sfx_away_touchdown_crowd": sfxAwayTdBoo = val.Trim().ToLowerInvariant(); break;
                    case "sfx_away_big_catch": sfxAwayBig = val.Trim().ToLowerInvariant(); break;      // negative (home crowd groans) | positive | off
                    case "sfx_away_big_air": sfxAwayBigAir = F(val, -1f); break;                      // pass distance that counts as "big" at the moment of the catch (default 15)
                    case "sfx_away_big_yards": sfxAwayBigYards = F(val, -1f); break;                    // -1 = the same as pa_bigplay
                    case "sfx_test": sfxTestPending = val.Trim(); break;
                    case "sfx_crowd_plays": sfxCrowdPlays = val.Trim() != "0"; break;
                    case "sfx_crowd_delay": sfxCrowdDelay = F(val, 0f); break;
                    case "sfx_third_down_fade": sfxBellFade = F(val, 0.8f); break;
                    case "sfx_whistle_file": sfxFileCfg["whistle"] = val.Trim().Trim('"'); break;
                    case "sfx_touchdown_file": sfxFileCfg["touchdown"] = val.Trim().Trim('"'); break;
                    case "sfx_third_down_file": sfxFileCfg["third_down"] = val.Trim().Trim('"'); break;
                    case "sfx_whistle_pitch": sfxPitchCfg["whistle"] = F(val, 0f); break;
                    case "sfx_touchdown_pitch": sfxPitchCfg["touchdown"] = F(val, 0f); break;
                    case "sfx_third_down_pitch": sfxPitchCfg["third_down"] = F(val, 0f); break;
                    case "music_volume": musVol = Mathf.Clamp01(F(val, 0.35f)); break;
                    case "music_fade_out": musFadeOut = F(val, 2f); break;
                    case "music_fade_in": musFadeIn = F(val, 0f); break;
                    case "music_decompress": musDecompress = val.Trim() != "0"; break;
                    case "referee_end_delay": refEndDelay = F(val, 2f); break;
                    case "music_delay": musDelay = F(val, 2f); break;
                    case "music_home_touchdown_only": musHomeTdOnly = val.Trim() != "0"; break;
                    case "music_touchdown_delay": musTdDelay = F(val, 0f); break;
                    case "music_highpass": musHp = F(val, 0f); musFxDirty = true; break;
                    case "music_lowpass": musLp = F(val, 0f); musFxDirty = true; break;
                    case "music_distortion": musDist = F(val, 0f); musFxDirty = true; break;
                    case "music_fade_delay": musFadeDelay = F(val, 2f); break;
                    case "music_touchdown_song": musTdSong = val.Trim(); musRescan = true; break;
                    case "music_touchdown_only": musTdOnly = val.Trim() != "0"; musRescan = true; break;
                    case "music_folder": musFolderCfg = val.Trim(); break;
                    case "music_resume": musResume = val.Trim() == "1"; break;
                    case "music_reverb": musReverb = val.Trim(); musFxDirty = true; break;
                    case "music_reverb_mix": musRevMix = F(val, -1f); musFxDirty = true; break;
                    case "music_reverb_decay_ms": musRevDecay = F(val, -1f); musFxDirty = true; break;
                    case "music_echo_ms": musEchoMs = F(val, -1f); musFxDirty = true; break;
                    case "music_echo_mix": musEchoMix = F(val, -1f); musFxDirty = true; break;
                    case "music_echo_feedback": musEchoFb = F(val, -1f); musFxDirty = true; break;
                    case "announcer_test": anTestPending = true; anTestArg = val.Trim(); break;
                    case "announcer_yards_skip":
                        foreach (string part in val.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)) { int sk; if (int.TryParse(part.Trim(), out sk)) anSkip.Add(sk); }
                        break;
                    case "announcer_yards_map":
                        foreach (string part in val.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)) { string[] kv = part.Split('='); int ka, kb; if (kv.Length == 2 && int.TryParse(kv[0].Trim(), out ka) && int.TryParse(kv[1].Trim(), out kb)) anMap[ka] = kb; }
                        break;
                    case "set_clock": setClockArg = val.Trim(); break;
                    case "dump_static": dumpStatic = val.Trim(); break;
                    case "pc_warn": pcWarn = F(val, 5f); break;
                    case "pc_pad": pcPad = F(val, 6f); break;
                    case "pc_top_gap": pcTopGap = val.Trim().ToLowerInvariant() == "off" ? -1f : F(val, 2f); break;
                    case "pc_normal_bg": { Color? c = ParseColor(val); if (c.HasValue) pcNormalBg = new Color(c.Value.r, c.Value.g, c.Value.b, c.Value.a >= 0f ? c.Value.a : 1f); break; }
                    case "pc_normal_text": { Color? c = ParseColor(val); if (c.HasValue) pcNormalText = new Color(c.Value.r, c.Value.g, c.Value.b, 1f); break; }
                    case "pc_warn_bg": { Color? c = ParseColor(val); if (c.HasValue) pcWarnBg = new Color(c.Value.r, c.Value.g, c.Value.b, c.Value.a >= 0f ? c.Value.a : 1f); break; }
                    case "pc_warn_text": { Color? c = ParseColor(val); if (c.HasValue) pcWarnText = new Color(c.Value.r, c.Value.g, c.Value.b, 1f); break; }
                    case "move": { string[] p = val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length >= 3) { ObjMod m = Mod(string.Join(" ", p, 0, p.Length - 2)); m.dx += F(p[p.Length - 2], 0f); m.dy += F(p[p.Length - 1], 0f); } break; }
                    case "pos": { string[] p = val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length >= 3) { ObjMod m = Mod(string.Join(" ", p, 0, p.Length - 2)); m.hasPos = true; m.px = F(p[p.Length - 2], 0f); m.py = F(p[p.Length - 1], 0f); } break; }
                    case "size": { string[] p = val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length >= 3) { ObjMod m = Mod(string.Join(" ", p, 0, p.Length - 2)); m.hasSize = true; m.sw = F(p[p.Length - 2], 0f); m.sh = F(p[p.Length - 1], 0f); } break; }
                    case "width": { string[] p = val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length >= 2) Mod(string.Join(" ", p, 0, p.Length - 1)).width = F(p[p.Length - 1], -1f); break; }
                    case "scale_set": { string[] p = val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length >= 2) Mod(string.Join(" ", p, 0, p.Length - 1)).scaleSet = F(p[p.Length - 1], 1f); break; }
                    case "scale_obj": { string[] p = val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length >= 2) Mod(string.Join(" ", p, 0, p.Length - 1)).sc = F(p[p.Length - 1], 1f); break; }
                    case "color_obj": { string[] p = val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length >= 2) { Color? c = ParseColor(p[p.Length - 1]); if (c.HasValue) Mod(string.Join(" ", p, 0, p.Length - 1)).col = c; } break; }
                }
            }
            fontAppliedFor = null; fontCfgVersion++;
            Logger.LogInfo("SCOREBUG config loaded: scale=" + scale + " ui_scale=" + uiScale + " offset=" + offX + "," + offY + " panelAlpha=" + panelAlpha + " hide=" + string.Join(",", new List<string>(hide).ToArray()) + " font='" + fontName + "'");
        }

        ObjMod Mod(string key)
        {
            key = key.Trim().ToLowerInvariant();
            ObjMod m;
            if (!objMods.TryGetValue(key, out m)) { m = new ObjMod(); objMods[key] = m; }
            return m;
        }

        static float F(string s, float d)
        {
            float v;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : d;
        }

        static Color? ParseColor(string s)
        {
            s = s.Trim();
            string low = s.ToLowerInvariant();
            if (low == "team" || low == "default" || low == "none" || low.Length == 0) return null;
            try
            {
                if (s[0] == '#')
                {
                    string h = s.Substring(1);
                    if (h.Length == 6 || h.Length == 8)
                    {
                        float r = Convert.ToInt32(h.Substring(0, 2), 16) / 255f, g = Convert.ToInt32(h.Substring(2, 2), 16) / 255f, b = Convert.ToInt32(h.Substring(4, 2), 16) / 255f;
                        float a = h.Length == 8 ? Convert.ToInt32(h.Substring(6, 2), 16) / 255f : -1f;
                        return new Color(r, g, b, a);
                    }
                    return null;
                }
                string[] p = s.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 3) return new Color(F(p[0], 0) / 255f, F(p[1], 0) / 255f, F(p[2], 0) / 255f, p.Length > 3 ? F(p[3], 255) / 255f : -1f);
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------- finding the bar
        void FindManager()
        {
            if (mgrType == null)
            {
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type t = null;
                    try { t = a.GetType("ScoreclockManager"); } catch { }
                    if (t != null) { mgrType = t; break; }
                }
                if (mgrType == null) return;
                foreach (FieldInfo f in mgrType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) fields[f.Name] = f;
            }
            UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(mgrType);
            foreach (UnityEngine.Object o in all)
            {
                Component c = o as Component;
                if (c == null || !c.gameObject.scene.IsValid()) continue;
                mgr = c;
                origScale.Clear(); origPos.Clear(); origFont.Clear(); forcedOff.Clear(); byName.Clear(); fontAppliedFor = null; haveRoot = false; fontDoneVersion = -1; origFontAsset.Clear(); noWrapDone.Clear(); objStates.Clear(); byPath.Clear(); warned.Clear(); panelsDirty = true; madePanels.Clear(); pcPanel = null;
                Logger.LogInfo("SCOREBUG found score bar on '" + c.gameObject.name + "'");
                try { DumpHierarchy(); } catch (Exception ex) { Logger.LogError("SCOREBUG hierarchy dump failed: " + ex.Message); }
                return;
            }
        }

        object Get(string field)
        {
            FieldInfo f;
            if (mgr == null || !fields.TryGetValue(field, out f)) return null;
            return f.GetValue(mgr);
        }

        Component GetC(string field) { return Get(field) as Component; }

        // ---------------------------------------------------------------- applying
        // ================================================================ EXPERT PICKS (pregame screen) ================================================================
        // Reads Mods/ScoreBug/experts.txt (written by build_experts.py) and overwrites the analysts on the EXPERT PICKS screen.
        class XPick { public string key, name, win, text, role = "", net = ""; public int ws, ls; }
        class XGame { public string verdict = ""; public List<XPick> picks = new List<XPick>(); }
        readonly Dictionary<string, XGame> xGames = new Dictionary<string, XGame>();
        DateTime xTime = DateTime.MinValue; float xNextCheck, xNextFind;
        bool xOn = true; int xCount = 0;
        Component xMgr; bool xWasActive; string xGameKey = ""; bool xWarnedNoGame; bool xErrOnce;
        readonly List<GameObject> xClones = new List<GameObject>();
        readonly Dictionary<string, object> xSprites = new Dictionary<string, object>();
        readonly Dictionary<string, Color> xTeamCol = new Dictionary<string, Color>();
        readonly Dictionary<Component, string> xApplied = new Dictionary<Component, string>();
        readonly Dictionary<Transform, Vector2[]> xOrigRects = new Dictionary<Transform, Vector2[]>();
        bool xLayoutMod;
        Vector2[] xOrigPos; Vector3[] xOrigScale; bool xOrigSaved;

        void LoadExperts()
        {
            xGames.Clear();
            string p = Path.Combine(dir, "experts.txt");
            if (!File.Exists(p)) return;
            XGame cur = null;
            foreach (string raw in File.ReadAllLines(p))
            {
                string ln = raw.Trim();
                if (ln.Length == 0 || ln[0] == '#') continue;
                if (ln.StartsWith("game ")) { cur = new XGame(); xGames[ln.Substring(5).Trim().ToUpperInvariant()] = cur; }
                else if (cur == null) continue;
                else if (ln.StartsWith("verdict ")) cur.verdict = ln.Substring(8).Trim();
                else if (ln.StartsWith("pick "))
                {
                    string[] f = ln.Substring(5).Split(new char[] { '|' }, 8);
                    bool meta = f.Length >= 8;                      // pick KEY|NAME|WIN|WS|LS|ROLE|NETWORK|TEXT  (older files: ...|LS|TEXT)
                    if (f.Length < 6) continue;
                    XPick k = new XPick(); k.key = f[0].Trim(); k.name = f[1].Trim(); k.win = f[2].Trim().ToUpperInvariant();
                    int.TryParse(f[3].Trim(), out k.ws); int.TryParse(f[4].Trim(), out k.ls);
                    if (meta) { k.role = f[5].Trim(); k.net = f[6].Trim(); k.text = f[7].Trim(); }
                    else { f = ln.Substring(5).Split(new char[] { '|' }, 6); k.text = f[5].Trim(); }
                    cur.picks.Add(k);
                }
            }
            Logger.LogInfo("SCOREBUG experts: loaded " + xGames.Count + " games");
        }

        static object XGet(object o, string name)
        {
            if (o == null) return null;
            for (Type t = o.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (f != null) return f.GetValue(o);
                PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(o, null);
            }
            return null;
        }

        static void XSet(object o, string name, object v)
        {
            for (Type t = o.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (f != null) { f.SetValue(o, v); return; }
                PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (p != null && p.CanWrite) { p.SetValue(o, v, null); return; }
            }
        }

        readonly HashSet<string> xCallWarned = new HashSet<string>();
        object XCall(object o, string name, params object[] args)
        {
            if (o == null) return null;
            foreach (MethodInfo m in o.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (m.Name == name && m.GetParameters().Length == args.Length) { try { return m.Invoke(o, args); } catch (Exception ex) { if (xCallWarned.Add(name)) Logger.LogWarning("SCOREBUG experts: " + name + " failed: " + ex.Message); } }
            return null;
        }

        string XAbbr(object team) { object a = XCall(team, "GetAbbreviation"); return a == null ? "" : a.ToString().ToUpperInvariant(); }

        static void XText(Component c, string s)
        {
            if (c == null) return;
            PropertyInfo p = c.GetType().GetProperty("text");
            if (p == null) return;
            object cur = p.GetValue(c, null);
            if (cur == null || cur.ToString() != s) p.SetValue(c, s, null);
        }

        static Component XComp(Transform t, string typeName)
        {
            if (t == null) return null;
            Type ty = FindType(typeName);
            if (ty == null) return null;
            foreach (Component c in t.GetComponentsInChildren(ty, true)) if (c.transform == t) return c;
            return null;
        }

        static Transform XChild(Transform t, string path)
        {
            Transform cur = t;
            foreach (string part in path.Split('/'))
            {
                Transform nx = null;
                for (int i = 0; i < cur.childCount; i++) { Transform c = cur.GetChild(i); if (c.name == part) { nx = c; break; } }
                if (nx == null) return null;
                cur = nx;
            }
            return cur;
        }

        static Color XToColor(object hsv)
        {
            if (hsv == null) return new Color(0.5f, 0.5f, 0.5f, 1f);
            Type t = hsv.GetType();
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                if (m.Name == "op_Implicit" && m.ReturnType == typeof(Color) && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == t)
                { try { Color c = (Color)m.Invoke(null, new object[] { hsv }); c.a = 1f; return c; } catch { } }
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                if (m.ReturnType == typeof(Color) && m.GetParameters().Length == 0 && m.Name != "get_color")
                { try { Color c = (Color)m.Invoke(hsv, null); c.a = 1f; return c; } catch { } }
            try
            {
                float h = Convert.ToSingle(XGet(hsv, "h") ?? XGet(hsv, "H") ?? 0f), s = Convert.ToSingle(XGet(hsv, "s") ?? XGet(hsv, "S") ?? 0f), v = Convert.ToSingle(XGet(hsv, "v") ?? XGet(hsv, "V") ?? 1f);
                if (h > 1.5f) h /= 360f; if (s > 1.5f) s /= 100f; if (v > 1.5f) v /= 100f;
                Color c = Color.HSVToRGB(h, s, v); c.a = 1f; return c;
            }
            catch { }
            return new Color(0.5f, 0.5f, 0.5f, 1f);
        }

        object XSprite(string key)
        {
            object sp;
            if (xSprites.TryGetValue(key, out sp)) return sp;
            sp = null;
            try
            {
                string fd = Path.Combine(dir, "faces");
                string p = Path.Combine(fd, key + ".png");
                if (!File.Exists(p)) p = Path.Combine(fd, "_default.png");
                if (!File.Exists(p)) Logger.LogWarning("SCOREBUG experts: no face file for '" + key + "' and no faces/_default.png - keeping the game's portrait");
                if (File.Exists(p))
                {
                    Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    Type ic = FindType("UnityEngine.ImageConversion");
                    MethodInfo li = ic == null ? null : ic.GetMethod("LoadImage", new Type[] { typeof(Texture2D), typeof(byte[]) });
                    if (li != null && (bool)li.Invoke(null, new object[] { tex, File.ReadAllBytes(p) }))
                    {
                        Type st = FindType("UnityEngine.Sprite");
                        MethodInfo cr = st.GetMethod("Create", new Type[] { typeof(Texture2D), typeof(Rect), typeof(Vector2) });
                        sp = cr.Invoke(null, new object[] { tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f) });
                    }
                }
            }
            catch (Exception ex) { Logger.LogWarning("SCOREBUG experts: face '" + key + "' failed: " + ex.Message); }
            xSprites[key] = sp;
            return sp;
        }

        void UpdateExperts()
        {
            if (Time.realtimeSinceStartup >= xNextCheck)
            {
                xNextCheck = Time.realtimeSinceStartup + 1f;
                try
                {
                    string p = Path.Combine(dir, "experts.txt");
                    DateTime t = File.Exists(p) ? File.GetLastWriteTimeUtc(p) : DateTime.MinValue;
                    if (t != xTime) { xTime = t; LoadExperts(); }
                }
                catch (Exception ex) { Logger.LogWarning("SCOREBUG experts load: " + ex.Message); }
            }
            if (!xOn || xGames.Count == 0) return;
            if (refInMatch) return;      // the expert-picks screen only exists in the menus: never search for it (a search of every object in the game, tens of ms) while a match is running
            if (xMgr == null || xMgr.gameObject == null)
            {
                if (Time.realtimeSinceStartup < xNextFind) return;
                xNextFind = Time.realtimeSinceStartup + xScanGap; xScanGap = Mathf.Min(xScanGap * 2f, 8f);
                Type gt = FindTypeAny("GameSetupManager");
                if (gt == null) return;
                xMgr = null;
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(gt)) { Component c = o as Component; if (c != null && c.gameObject.scene.IsValid()) { xMgr = c; break; } }
                if (xMgr == null) return;
                xScanGap = 1f;
            }
            Component epc = XGet(xMgr, "expertPicks_Trans") as Component;
            bool active = epc != null && epc.gameObject.activeInHierarchy;
            if (!active) { xWasActive = false; return; }
            bool first = !xWasActive;
            xWasActive = true;
            object home = XGet(xMgr, "homeTeamData"), away = XGet(xMgr, "awayTeamData");
            string key = XAbbr(away) + "@" + XAbbr(home);
            XGame g;
            if (!xGames.TryGetValue(key, out g) || g.picks.Count == 0)
            {
                if (first && !xWarnedNoGame) { xWarnedNoGame = true; Logger.LogInfo("SCOREBUG experts: no picks for " + key + " in experts.txt - leaving the game's own"); }
                if (xLayoutMod) { List<Component> rs = new List<Component>(); Array sa = XGet(xMgr, "expertPicks") as Array; if (sa != null) foreach (object o in sa) rs.Add((Component)o); XRestoreLayout(rs); }
                return;
            }
            if (first) xWarnedNoGame = false;
            Array slotsA = XGet(xMgr, "expertPicks") as Array;
            if (slotsA == null || slotsA.Length == 0) return;
            List<Component> slots = new List<Component>();
            foreach (object s in slotsA) slots.Add((Component)s);
            if (!xOrigSaved)
            {
                xOrigSaved = true;
                xOrigPos = new Vector2[slots.Count]; xOrigScale = new Vector3[slots.Count];
                for (int i = 0; i < slots.Count; i++) { xOrigPos[i] = GetV2(slots[i].transform, "anchoredPosition"); xOrigScale[i] = slots[i].transform.localScale; }
            }
            if (first)
            {
                // remember the colour the game gave each team's slot background, before we change anything
                xTeamCol.Clear(); xApplied.Clear();
                foreach (Component s in slots)
                {
                    string ab = XAbbr(XGet(s, "winningTeam")); Component bg = XGet(s, "teamBackground_Img") as Component;
                    if (ab.Length > 0 && bg != null && !xTeamCol.ContainsKey(ab)) xTeamCol[ab] = GetColor(bg);
                }
            }
            int n = g.picks.Count;
            if (xCount > 0 && n > xCount) n = xCount;
            // enough slot objects (clone the last one when more than the game's 4 are wanted)
            List<Component> all = new List<Component>(slots);
            if (first)
            {
                foreach (GameObject c in xClones) if (c != null) UnityEngine.Object.Destroy(c);
                xClones.Clear();
            }
            Component tmpl = slots[slots.Count - 1];
            if (first)
            {
                MethodInfo inst = typeof(UnityEngine.Object).GetMethod("Instantiate", new Type[] { typeof(UnityEngine.Object), typeof(Transform) });
                for (int i = slots.Count; i < n; i++)
                {
                    UnityEngine.Object cl = (UnityEngine.Object)inst.Invoke(null, new object[] { tmpl.gameObject, tmpl.transform.parent });
                    cl.name = "Expert Pick Slot " + (i + 1) + " (mod)";
                    xClones.Add((GameObject)cl);
                    Vector2[] tor; if (xOrigRects.TryGetValue(tmpl.transform, out tor)) xOrigRects[((GameObject)cl).transform] = tor;   // clones start from the template's ORIGINAL layout
                }
            }
            foreach (GameObject c in xClones) if (c != null) { Component sc = XSlotOf(c); if (sc != null) all.Add(sc); }
            // layout
            float full = 1717f, cell = 432f, left = -860f;
            float scale = 1f, startX = left;
            float total = n * cell - 10f;
            if (total > full) scale = full / total; else startX = left + (full - total) / 2f;
            if (first)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    bool use = i < n;
                    all[i].gameObject.SetActive(use);
                    if (!use) continue;
                    Transform tr = all[i].transform;
                    Vector2 op = i < xOrigPos.Length ? xOrigPos[i] : xOrigPos[xOrigPos.Length - 1];
                    SetV2(tr, "anchoredPosition", new Vector2(startX + i * cell * scale, op.y - 533f * (1f - scale) / 2f));
                    Vector3 os = i < xOrigScale.Length ? xOrigScale[i] : xOrigScale[xOrigScale.Length - 1];
                    tr.localScale = new Vector3(os.x * scale, os.y * scale, os.z);
                }
            }
            string ha = XAbbr(home);
            object homeT = home, awayT = away;
            for (int i = 0; i < n && i < all.Count; i++)
            {
                XPick pk = g.picks[i]; Component sl = all[i]; Transform tr = sl.transform;
                bool winHome = pk.win == ha;
                object wt = winHome ? homeT : awayT, lt = winHome ? awayT : homeT;
                Transform nameT = XChild(tr, "Name");
                XText(XComp(nameT, "TMPro.TMP_Text"), pk.name.ToUpperInvariant());
                if (nameT != null && (pk.role.Length > 0 || pk.net.Length > 0))
                {
                    Transform sepT = XChild(tr, "Separator"), anT = XChild(tr, "Analysis");
                    if (!xOrigRects.ContainsKey(tr) && sepT != null && anT != null) xOrigRects[tr] = new Vector2[] { GetV2(nameT, "anchoredPosition"), GetV2(sepT, "anchoredPosition"), GetV2(anT, "anchoredPosition") };
                    Vector2[] o; 
                    if (xOrigRects.TryGetValue(tr, out o))
                    {
                        xLayoutMod = true;
                        XPos(nameT, new Vector2(o[0].x, o[0].y + 12f));         // name nudged up, then role, then network, then the divider
                        Component rt = XExtra(tr, nameT, "Role (mod)", o[0].y - 22f, 19f, new Color(0.78f, 0.80f, 0.84f, 1f));
                        Component nt = XExtra(tr, nameT, "Network (mod)", o[0].y - 46f, 17f, new Color(0.56f, 0.60f, 0.66f, 1f));
                        XPos(sepT, new Vector2(o[1].x, o[1].y - 14f)); XPos(anT, new Vector2(o[2].x, o[2].y - 14f));
                        if (rt != null) { rt.gameObject.SetActive(pk.role.Length > 0); XText(rt, pk.role.ToUpperInvariant()); }
                        if (nt != null) { nt.gameObject.SetActive(pk.net.Length > 0); XText(nt, pk.net.ToUpperInvariant()); }
                    }
                }
                XText(XComp(XChild(tr, "Analysis"), "TMPro.TMP_Text"), pk.text);
                XText(XComp(XChild(tr, "Score Background/Score Value"), "TMPro.TMP_Text"), pk.ws + " - " + pk.ls);
                // the game may (re)fill a slot after the screen opens, so check every frame and redo whatever it overwrote
                string cur = XAbbr(XGet(sl, "winningTeam"));
                string done; xApplied.TryGetValue(sl, out done);
                Component bg = XGet(sl, "teamBackground_Img") as Component;
                if (cur != done && cur.Length > 0 && bg != null && !xTeamCol.ContainsKey(cur)) xTeamCol[cur] = GetColor(bg);   // a colour the game itself chose for that team
                if (cur != pk.win || done != pk.win)
                {
                    XSet(sl, "winningTeam", wt); XSet(sl, "losingTeam", lt);
                    Component logo = XGet(sl, "teamLogo_Img") as Component;
                    if (logo != null) XCall(logo, "Set", wt);
                    if (bg != null)
                    {
                        Color c;
                        if (xTeamCol.TryGetValue(pk.win, out c)) SetColor(bg, c);
                        else SetColor(bg, XToColor(XCall(wt, "GetPrimaryColor")));
                    }
                    xApplied[sl] = pk.win;
                }
                Component img = XComp(XChild(tr, "Portrait/Portrait Image"), "UnityEngine.UI.Image");
                object sp = XSprite(pk.key);
                if (img != null && sp != null)
                {
                    PropertyInfo sp1 = img.GetType().GetProperty("sprite");
                    if (sp1 != null && !object.ReferenceEquals(sp1.GetValue(img, null), sp)) sp1.SetValue(img, sp, null);
                }
            }
            Component vt = XGet(xMgr, "verdict_Txt") as Component;
            if (vt != null && g.verdict.Length > 0) XText(vt, g.verdict);
        }

        static void XPos(Transform t, Vector2 v)
        {
            if (t == null) return;
            Vector2 cur = GetV2(t, "anchoredPosition");
            if (Math.Abs(cur.x - v.x) > 0.01f || Math.Abs(cur.y - v.y) > 0.01f) SetV2(t, "anchoredPosition", v);
        }

        // a dimmer, smaller line under the analyst's name (cloned from the Name text); returns null when it cannot be made
        Component XExtra(Transform slot, Transform nameT, string objName, float y, float size, Color col)
        {
            Transform t = XChild(slot, objName);
            if (t == null)
            {
                MethodInfo inst = typeof(UnityEngine.Object).GetMethod("Instantiate", new Type[] { typeof(UnityEngine.Object), typeof(Transform) });
                UnityEngine.Object cl = (UnityEngine.Object)inst.Invoke(null, new object[] { nameT.gameObject, nameT.parent });
                cl.name = objName;
                t = ((GameObject)cl).transform;
            }
            Component tmp = XComp(t, "TMPro.TMP_Text");
            if (tmp == null) return null;
            XPos(t, new Vector2(GetV2(nameT, "anchoredPosition").x, y));
            Vector2 sd = GetV2(nameT, "sizeDelta"); Vector2 want = new Vector2(sd.x, 24f);
            if (Math.Abs(GetV2(t, "sizeDelta").y - 24f) > 0.01f) SetV2(t, "sizeDelta", want);
            PropertyInfo fs = tmp.GetType().GetProperty("fontSize");
            if (fs != null && Math.Abs((float)fs.GetValue(tmp, null) - size) > 0.01f) fs.SetValue(tmp, size, null);
            // one line only: shrink long roles / outlets to fit the card instead of wrapping into the name
            NoWrap(tmp);
            PropertyInfo au = tmp.GetType().GetProperty("enableAutoSizing");
            if (au != null) au.SetValue(tmp, true, null);
            PropertyInfo fmx = tmp.GetType().GetProperty("fontSizeMax"); if (fmx != null) fmx.SetValue(tmp, size, null);
            PropertyInfo fmn = tmp.GetType().GetProperty("fontSizeMin"); if (fmn != null) fmn.SetValue(tmp, size * 0.55f, null);
            PropertyInfo ov = tmp.GetType().GetProperty("overflowMode");
            if (ov != null && ov.PropertyType.IsEnum) { try { ov.SetValue(tmp, Enum.Parse(ov.PropertyType, "Ellipsis"), null); } catch { } }
            if (Differs(GetColor(tmp), col)) SetColor(tmp, col);
            return tmp;
        }

        void XRestoreLayout(List<Component> slots)
        {
            if (!xLayoutMod) return;
            xLayoutMod = false;
            foreach (Component s in slots)
            {
                if (s == null) continue;
                Vector2[] o;
                if (xOrigRects.TryGetValue(s.transform, out o))
                {
                    XPos(XChild(s.transform, "Name"), o[0]); XPos(XChild(s.transform, "Separator"), o[1]); XPos(XChild(s.transform, "Analysis"), o[2]);
                }
                foreach (string nm in new string[] { "Role (mod)", "Network (mod)" }) { Transform t = XChild(s.transform, nm); if (t != null) t.gameObject.SetActive(false); }
            }
        }

        static Component XSlotOf(GameObject go)
        {
            Type t = FindType("ExpertPickSlot");
            if (t == null) return null;
            foreach (Component c in go.transform.GetComponentsInChildren(t, true)) return c;
            return null;
        }

        // ================================================================ STAT BAR (replaces the corner drive / player stat boxes) ================================================================
        // The game's own popups (PopupStatsManager) keep running but are made invisible; their numbers are shown in a slim bar above the score bar instead.
        bool sbOn = true; float sbH = 40f, sbSize = 22f, sbGap = 0f, sbHold = 4f, sbAnim = 0.28f;
        Color sbBg = new Color(0.04f, 0.04f, 0.05f, 0.96f);
        Component sbMgr; float sbNextFind;
        GameObject sbRoot, sbBox; Transform sbParent;
        Component sbTxt, sbBgImg, sbLine, sbLogo, sbBoxImg;
        string sbLastText = "", sbLastTeam = ""; bool sbErrOnce;
        Transform sbBar; int sbState; float sbT, sbHoldEnd; string sbShownKey = ""; string sbLastLog = ""; int sbLogs;
        // teams seen so far (most recent first, two at most) and the team of the last drive summary: the game files a drive summary under whoever has the ball NOW, which after a punt / turnover on downs is the wrong side
        object sbTeamA, sbTeamB; string sbLastDriveAbbr = ""; bool sbDriveLatched, sbDriveMembersLogged; int sbDriveMirrorSide; bool sbDriveHide, sbHideTurnover = true; string sbDriveMirrorAbbr = ""; object sbDriveTeam; bool sbDriveFlip = true;
        void SbSeeTeam(object t)
        {
            if (t == null) return;
            string a = XAbbr(t); if (a.Length == 0) return;
            if (sbTeamA != null && XAbbr(sbTeamA) == a) { sbTeamA = t; return; }
            sbTeamB = sbTeamA; sbTeamA = t;
        }
        // injury popup (GUI_InjuryPopup): the injured-player / returning-player strips are shown in the same bar
        bool sbInjOn = true; Component sbInj; float sbInjNextFind; string sbInjText = "", sbInjKey = ""; Component sbInjLogo, sbInjBg; bool sbInjSeenOffI, sbInjSeenOffR; string sbInjPh, sbInjLogged = "";
        string sbChoice = ""; float sbRootW = 400f; Vector3 sbOrigScale; bool sbHaveScale, sbScaleZeroed;

        // starting lineup strip (GUI_StartingLineupWindow): shown in the same bar, one position group at a time as the game cycles them
        bool sbLuOn = true; Component sbLu; float sbLuNextFind; Vector3 sbLuScale; bool sbLuHaveScale, sbLuZeroed; string sbLuText = "";

        string SbLineup(object lu)
        {
            string d = "#9AA3AD";
            string title = SbT(lu, "positionGroup_Txt").ToUpperInvariant();
            StringBuilder sb = new StringBuilder();
            int shown = 0;
            Array items = XGet(lu, "startingLineupItems") as Array;
            if (items != null)
                foreach (object it in items)
                {
                    if (it == null) continue;
                    GameObject go = XGet(it, "mainWindow_GO") as GameObject;
                    object iv = XCall(it, "IsVisible");
                    bool on = (iv is bool) ? (bool)iv : (go != null && go.activeSelf);
                    if (!on) continue;
                    string fn = SbT(it, "firstName_Txt"), ln = SbT(it, "lastName_Txt");
                    if (ln.Length == 0) continue;
                    string nm = (fn.Length > 0 ? fn.Substring(0, 1) + ". " : "") + ln;
                    string num = SbT(it, "number_Txt").TrimStart('#'), pos = SbT(it, "position_Txt");
                    if (shown > 0) sb.Append("     ");
                    sb.Append("<color=" + d + ">" + num + " " + pos + "</color> <b>" + nm.ToUpperInvariant() + "</b>");
                    shown++;
                }
            if (shown == 0) return "";      // between groups the game empties its items: the caller keeps the last line
            return "<color=#FFD21F>" + title + "</color>     " + sb.ToString();
        }

        // penalty window (GUI_Penalties): its "information" half is replaced by the bar; the accept / decline half stays exactly as the game draws it so the buttons keep working
        bool sbPenOn = true; Component sbPen, sbGs; float sbPenNextFind, sbGsNextFind; Vector3 sbPenScale; bool sbPenHaveScale, sbPenZeroed; Transform sbPenInfo, sbPenDec; string sbPenText = ""; bool sbPenMove = true, sbPenDecMoved, sbPenDetail; float sbPenY = 160f; bool sbPenLayout; Vector2 sbPenDecOrig; bool sbPenDecSaved;

        readonly Dictionary<string, object> sbTeams = new Dictionary<string, object>(); string sbPenLogKey = ""; bool sbTeamsScanned;
        // the game keeps every team it has loaded in TeamDataCache.cachedTeamData (static, keyed by team id)
        object SbTeamFromCache(string abbr)
        {
            try
            {
                Type ct = FindTypeAny("TeamDataCache"); if (ct == null) return null;
                FieldInfo f = ct.GetField("cachedTeamData", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                System.Collections.IDictionary d = f == null ? null : f.GetValue(null) as System.Collections.IDictionary; if (d == null) return null;
                foreach (object v in d.Values) if (v != null && XAbbr(v).ToUpperInvariant() == abbr) return v;
            }
            catch { }
            return null;
        }

        object SbTeamByAbbr(string abbr)
        {
            object t;
            if (sbTeams.TryGetValue(abbr, out t)) return t;
            t = SbTeamFromCache(abbr); if (t != null) { sbTeams[abbr] = t; return t; }
            if (sbTeamsScanned) return null;
            sbTeamsScanned = true;
            Type tt = FindTypeAny("TeamData");
            if (tt != null && typeof(UnityEngine.Object).IsAssignableFrom(tt))
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(tt))
                {
                    if (o == null) continue;
                    string a = XAbbr(o).ToUpperInvariant();
                    if (a.Length > 0 && !sbTeams.ContainsKey(a)) sbTeams[a] = o;
                }
            Logger.LogInfo("SCOREBUG statbar: team scan found " + sbTeams.Count + " teams");
            return sbTeams.TryGetValue(abbr, out t) ? t : null;
        }

        // the team a PlayerData / Penalty belongs to, found by reflection: any member that is a TeamData, or a no-argument method returning one
        static object SbTeamIn(object o)
        {
            if (o == null) return null;
            BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            for (Type t = o.GetType(); t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (FieldInfo f in t.GetFields(bf | BindingFlags.DeclaredOnly)) if (f.FieldType.Name == "TeamData") { try { object v = f.GetValue(o); if (v != null) return v; } catch { } }
                foreach (PropertyInfo p in t.GetProperties(bf | BindingFlags.DeclaredOnly)) if (p.PropertyType.Name == "TeamData" && p.GetIndexParameters().Length == 0 && p.CanRead) { try { object v = p.GetValue(o, null); if (v != null) return v; } catch { } }
                foreach (MethodInfo m in t.GetMethods(bf | BindingFlags.DeclaredOnly)) if (m.ReturnType.Name == "TeamData" && m.GetParameters().Length == 0 && !m.IsSpecialName) { try { object v = m.Invoke(o, null); if (v != null) return v; } catch { } }
            }
            return null;
        }

        GameObject sbMirror; string sbMirrorKey = ""; bool sbPenTeamDump;
        // fallback: copy the game's own footer logo (already drawn for the right team) into the box
        void SbMirrorLogo(bool want, Component src, string key)
        {
            if (!want || src == null || sbBox == null) { if (sbMirror != null && sbMirror.activeSelf) sbMirror.SetActive(false); return; }
            if (sbMirror == null || sbMirrorKey != key)
            {
                if (sbMirror != null) UnityEngine.Object.Destroy(sbMirror);
                MethodInfo inst = typeof(UnityEngine.Object).GetMethod("Instantiate", new Type[] { typeof(UnityEngine.Object), typeof(Transform) });
                UnityEngine.Object cl = (UnityEngine.Object)inst.Invoke(null, new object[] { src.gameObject, sbBox.transform });
                cl.name = "TeamLogoMirror"; sbMirror = (GameObject)cl; sbMirror.SetActive(true);
                Rect(sbMirror.transform, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, new Vector2(sbH * 1.0f, sbH * 1.0f), new Vector2(0f, 0f));
                sbMirrorKey = key;
            }
            if (!sbMirror.activeSelf) sbMirror.SetActive(true);
        }

        static Transform SbKid(Transform t, string name)
        {
            if (t == null) return null;
            for (int i = 0; i < t.childCount; i++) { Transform c = t.GetChild(i); if (c.name == name) return c; }
            return null;
        }

        static void SbStretch(Transform t, float ax0, float ay0, float ax1, float ay1, float ox0, float oy0, float ox1, float oy1)
        {
            if (t == null) return;
            SetV2(t, "anchorMin", new Vector2(ax0, ay0)); SetV2(t, "anchorMax", new Vector2(ax1, ay1)); SetV2(t, "pivot", new Vector2(0.5f, 0.5f));
            SetV2(t, "offsetMin", new Vector2(ox0, oy0)); SetV2(t, "offsetMax", new Vector2(ox1, oy1));
        }

        static void SbLabel(Transform t, float x, float w, float size)
        {
            if (t == null) return;
            SetV2(t, "anchorMin", new Vector2(0f, 0.5f)); SetV2(t, "anchorMax", new Vector2(0f, 0.5f)); SetV2(t, "pivot", new Vector2(0f, 0.5f));
            SetV2(t, "sizeDelta", new Vector2(w, 34f)); SetV2(t, "anchoredPosition", new Vector2(x, 0f));
            Component tmp = XComp(t, "TMPro.TMP_Text");
            if (tmp == null) return;
            NoWrap(tmp);
            PropertyInfo au = tmp.GetType().GetProperty("enableAutoSizing"); if (au != null) au.SetValue(tmp, true, null);
            PropertyInfo mx = tmp.GetType().GetProperty("fontSizeMax"); if (mx != null) mx.SetValue(tmp, size, null);
            PropertyInfo mn = tmp.GetType().GetProperty("fontSizeMin"); if (mn != null) mn.SetValue(tmp, size * 0.6f, null);
            PropertyInfo fs = tmp.GetType().GetProperty("fontSize"); if (fs != null) fs.SetValue(tmp, size, null);
        }

        // the accept / decline panel as one slim strip: header and footer hidden (the bar says all that), the two buttons side by side
        static void SbPenCompact(Transform dec)
        {
            Transform hd = SbKid(dec, "Header"), ft = SbKid(dec, "Footer");
            if (hd != null) hd.localScale = Vector3.zero;
            if (ft != null) ft.localScale = Vector3.zero;
            Transform box = SbKid(dec, "Accept / Decline");
            SbStretch(box, 0f, 0f, 1f, 1f, 6f, 4f, -6f, -4f);
            Transform ac = SbKid(box, "Accept Button"), dc = SbKid(box, "Decline Button");
            SbStretch(ac, 0f, 0f, 0.5f, 1f, 0f, 0f, -3f, 0f);
            SbStretch(dc, 0.5f, 0f, 1f, 1f, 3f, 0f, 0f, 0f);
            foreach (Transform b in new Transform[] { ac, dc })
            {
                SbLabel(SbKid(b, "Title"), 12f, 110f, 24f);
                SbLabel(SbKid(b, "Result"), 128f, 300f, 22f);
            }
        }

        static string SbShortName(string full)
        {
            full = full.Trim();
            int i = full.IndexOf(' ');
            return i > 0 ? full.Substring(0, 1) + ". " + full.Substring(i + 1) : full;
        }

        string SbPenalty(object pn, string abbr)
        {
            string d = "#9AA3AD";
            string what = SbT(pn, "penaltyCommitted_Txt").ToUpperInvariant().Trim();
            string nm = XGet(pn, "penalizedPlayer") == null ? "" : SbT(pn, "playerName_Txt").ToUpperInvariant().Trim();
            if (nm == "PLAYER FULLNAME") nm = "";
            if (what.Length == 0) return "";
            // "NEUTRAL ZONE INFRACTION 5 YARDS - AGAINST THE DEFENSE"  ->  "NEUTRAL ZONE INFRACTION"
            what = System.Text.RegularExpressions.Regex.Replace(what, @"\s*-?\s*AGAINST THE (OFFENSE|DEFENSE)\s*$", "").Trim();
            string yards = "";
            System.Text.RegularExpressions.Match ym = System.Text.RegularExpressions.Regex.Match(what, @"\s+(\d+)\s+YARDS?");
            if (ym.Success) { yards = ym.Groups[1].Value; what = what.Remove(ym.Index, ym.Length).Trim(); }
            StringBuilder sb = new StringBuilder("<b>" + what + "</b>");
            if (sbPenDetail && yards.Length > 0) sb.Append("  <color=" + d + ">" + yards + " YDS</color>");
            string last = nm; int sp = nm.IndexOf(' '); if (sp > 0) last = nm.Substring(sp + 1).Trim();     // surname only
            string num = SbT(pn, "playerNumber_Txt").TrimStart('#');
            if (last.Length > 0) sb.Append("     <color=" + d + ">" + num + "</color> <b>" + last + "</b>");
            if (sbPenDetail && abbr.Length > 0) sb.Append("     <color=" + d + ">" + abbr + "</color>");
            return sb.ToString();
        }

        static string SbT(object mgr, string field)
        {
            Component c = XGet(mgr, field) as Component;
            if (c == null) return "";
            PropertyInfo p = c.GetType().GetProperty("text");
            object v = p == null ? null : p.GetValue(c, null);
            string s = v == null ? "" : v.ToString().Trim();
            return s;
        }

        static bool SbActive(object mgr, string goField)
        {
            GameObject g = XGet(mgr, goField) as GameObject;
            return g != null && g.activeInHierarchy;
        }

        static int SbInt(string s) { int n; return int.TryParse(s.Trim(), out n) ? n : 0; }

        string SbDrive(object m)
        {
            string d = "#9AA3AD";
            return "<color=#FFD21F>DRIVE</color>   <b>" + SbT(m, "driveStats_Plays_Txt") + "</b> <color=" + d + ">PLAYS</color>   <b>" + SbT(m, "driveStats_Yards_Txt") + "</b> <color=" + d + ">YDS</color>   <b>" + SbT(m, "driveStats_TimeOfPossession_Txt") + "</b> <color=" + d + ">TOP</color>";
        }

        string SbPlayer(object m)
        {
            string d = "#9AA3AD";
            string head = "<color=" + d + ">" + SbT(m, "playerNumber_Txt") + "  " + SbT(m, "playerPosition_Txt") + "</color>  <b>" + SbT(m, "playerName_Txt").ToUpperInvariant() + "</b>";
            StringBuilder sb = new StringBuilder(head);
            string pos = SbT(m, "playerPosition_Txt").Trim().ToUpperInvariant();
            bool useQb = pos == "QB" || sbChoice == "QB", useOff = sbChoice == "OFF" && !useQb, useDef = sbChoice == "DEF" && !useQb;
            if (!useQb && !useOff && !useDef) { useQb = SbActive(m, "qbStatsSection_GO"); useOff = !useQb && SbActive(m, "offensiveStatsSection_GO"); useDef = !useQb && !useOff && SbActive(m, "defensiveStatsSection_GO"); }
            // a QB who ran the ball (scramble): the game shows its rushing section, and the passing fields are still the unfilled placeholder ("000") - show what the game shows
            if (useQb && !SbActive(m, "qbStatsSection_GO") && SbActive(m, "offensiveStatsSection_GO")) { useQb = false; useOff = true; }
            else if (useQb && SbT(m, "qbStats_Completions_Txt").Trim() == "000" && SbActive(m, "offensiveStatsSection_GO")) { useQb = false; useOff = true; }
            if (useQb)
            {
                sb.Append("   <b>" + SbT(m, "qbStats_Completions_Txt") + "</b> <color=" + d + ">CMP</color>");
                sb.Append("   <b>" + SbT(m, "qbStats_PassYards_Txt") + "</b> <color=" + d + ">YDS</color>");
                sb.Append("   <b>" + SbT(m, "qbStats_Touchdowns_Txt") + "</b> <color=" + d + ">TD</color>");
                sb.Append("   <b>" + SbT(m, "qbStats_Interceptions_Txt") + "</b> <color=" + d + ">INT</color>");
            }
            else if (useOff)
            {
                int ru = SbInt(SbT(m, "offStats_Rushes_Txt")), rec = SbInt(SbT(m, "offStats_Receptions_Txt")), tg = SbInt(SbT(m, "offStats_Targets_Txt")), td = SbInt(SbT(m, "offStats_Touchdowns_Txt"));
                if (ru > 0 || (rec == 0 && tg == 0)) sb.Append("   <b>" + ru + "</b> <color=" + d + ">CAR</color>  <b>" + SbT(m, "offStats_RushYards_Txt") + "</b> <color=" + d + ">YDS</color>");
                if (rec > 0 || tg > 0) sb.Append("   <b>" + rec + "</b> <color=" + d + ">REC</color>  <b>" + SbT(m, "offStats_ReceivingYards_Txt") + "</b> <color=" + d + ">YDS</color>");
                if (td > 0) sb.Append("   <b>" + td + "</b> <color=" + d + ">TD</color>");
            }
            else if (useDef)
            {
                sb.Append("   <b>" + SbInt(SbT(m, "defStats_Tackles_Txt")) + "</b> <color=" + d + ">TKL</color>");
                string[][] extra = { new string[] { "defStats_Sacks_Txt", "SACK" }, new string[] { "defStats_Interceptions_Txt", "INT" }, new string[] { "defStats_DeflectedPasses_Txt", "PD" }, new string[] { "defStats_FumbleRecoveries_Txt", "FR" } };
                foreach (string[] e in extra) { int n = SbInt(SbT(m, e[0])); if (n > 0) sb.Append("   <b>" + n + "</b> <color=" + d + ">" + e[1] + "</color>"); }
            }
            return sb.ToString();
        }

        void SbBuild(Transform parent, object m)
        {
            if (sbRoot != null) UnityEngine.Object.Destroy(sbRoot);
            sbRoot = MakeRect(parent, "SB_StatBar"); sbParent = parent;
            float boxW = sbH * 1.4f;
            // container: sits flush on top of the score block and clips, so the bar slides up out of it and back down into it
            Rect(sbRoot.transform, 0.5f, 1f, 0.5f, 1f, 0.5f, 0f, new Vector2(520f, sbH), new Vector2(0f, 10f + sbGap));
            Type mask = FindType("UnityEngine.UI.RectMask2D");
            if (mask != null) sbRoot.AddComponent(mask);
            GameObject barGo = MakeRect(sbRoot.transform, "Bar"); sbBar = barGo.transform;
            SetV2(sbBar, "anchorMin", new Vector2(0f, 0f)); SetV2(sbBar, "anchorMax", new Vector2(1f, 1f)); SetV2(sbBar, "pivot", new Vector2(0.5f, 0.5f));
            SetV2(sbBar, "offsetMin", new Vector2(0f, 0f)); SetV2(sbBar, "offsetMax", new Vector2(0f, 0f));
            Component img;
            GameObject bg = MakeImage(sbBar, "BG", sbBg, out img); sbBgImg = img;
            SetV2(bg.transform, "anchorMin", new Vector2(0f, 0f)); SetV2(bg.transform, "anchorMax", new Vector2(1f, 1f)); SetV2(bg.transform, "offsetMin", new Vector2(0f, 0f)); SetV2(bg.transform, "offsetMax", new Vector2(0f, 0f));
            // team colour box (plain image) with a copy of the game's own logo component on top, so the logo handling stays the game's
            sbBox = MakeImage(sbBar, "TeamBox", new Color(0.3f, 0.3f, 0.3f, 1f), out img); sbBoxImg = img;
            Rect(sbBox.transform, 0f, 0f, 0f, 1f, 0f, 0.5f, new Vector2(boxW, 0f), new Vector2(0f, 0f));
            sbLogo = null;
            Component srcLogo = XGet(m, "playerStats_TeamLogo_Img") as Component;
            if (srcLogo != null)
            {
                MethodInfo inst = typeof(UnityEngine.Object).GetMethod("Instantiate", new Type[] { typeof(UnityEngine.Object), typeof(Transform) });
                UnityEngine.Object cl = (UnityEngine.Object)inst.Invoke(null, new object[] { srcLogo.gameObject, sbBox.transform });
                cl.name = "TeamLogo"; GameObject lg = (GameObject)cl; lg.SetActive(true);
                Rect(lg.transform, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, new Vector2(sbH * 1.0f, sbH * 1.0f), new Vector2(0f, 0f));
                sbLogo = null;
                foreach (Component lc in lg.transform.GetComponentsInChildren(srcLogo.GetType(), true)) { sbLogo = lc; break; }
                Logger.LogInfo("SCOREBUG statbar: logo component " + (sbLogo == null ? "NOT FOUND" : sbLogo.GetType().Name));
            }
            GameObject ln = MakeImage(sbBar, "Line", new Color(1f, 1f, 1f, 1f), out img); sbLine = img;
            Rect(ln.transform, 0f, 0f, 1f, 0f, 0.5f, 0f, new Vector2(0f, 3f), new Vector2(0f, 0f));
            sbTxt = MakeTmp(sbBar, "Txt", "", sbSize, new Color(1f, 1f, 1f, 1f), "MidlineLeft", true);
            Rect(sbTxt.transform, 0f, 0.5f, 0f, 0.5f, 0f, 0.5f, new Vector2(400f, sbH), new Vector2(boxW + 16f, 1f));
            sbLastText = ""; sbLastTeam = ""; sbState = 0; sbT = 0f; sbShownKey = "";
        }

        void SbLog(string s) { if (s != sbLastLog && sbLogs < 60) { sbLastLog = s; sbLogs++; Logger.LogInfo("SCOREBUG statbar: " + s); } }

        void UpdateStatBar()
        {
            Component cg = GetC("mainWindow_CG");
            if (cg == null) return;
            if (sbMgr == null || sbMgr.gameObject == null)
            {
                if (Time.realtimeSinceStartup < sbNextFind) return;
                sbNextFind = Time.realtimeSinceStartup + 1f;
                Type pt = FindTypeAny("PopupStatsManager");
                if (pt == null) return;
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(pt)) { Component c = o as Component; if (c != null && c.gameObject.scene.IsValid()) { sbMgr = c; break; } }
                if (sbMgr == null) return;
                sbHaveScale = false;
            }
            // the game's own corner boxes: keep running (so the numbers update) but make them invisible
            Component pcg = XGet(sbMgr, "mainWindow_CG") as Component;
            if (pcg != null)
            {
                Transform pt2 = pcg.transform;
                if (!sbHaveScale) { sbOrigScale = pt2.localScale; sbHaveScale = true; sbScaleZeroed = false; }
                if (sbOn) { if (!sbScaleZeroed || pt2.localScale != Vector3.zero) { if (!sbScaleZeroed && pt2.localScale != Vector3.zero) sbOrigScale = pt2.localScale; pt2.localScale = Vector3.zero; sbScaleZeroed = true; } }
                else if (sbScaleZeroed) { pt2.localScale = sbOrigScale; sbScaleZeroed = false; }
            }
            // belt and braces: also switch off the popup window's own Canvas, so nothing of it renders whatever the game does to its scale
            Component pcv = XGet(sbMgr, "mainWindow_Canvas") as Component;
            if (pcv != null)
            {
                PropertyInfo en = pcv.GetType().GetProperty("enabled");
                if (en != null) { bool on = (bool)en.GetValue(pcv, null); if (on == sbOn) en.SetValue(pcv, !sbOn, null); }
            }
            if (!sbOn) { if (sbRoot != null && sbRoot.activeSelf) sbRoot.SetActive(false); return; }

            // the game's starting-lineup strip: hidden the same way, its content is shown in the bar instead
            if (sbLu == null || sbLu.gameObject == null)
            {
                sbLu = null;
                if (Time.realtimeSinceStartup >= sbLuNextFind)
                {
                    sbLuNextFind = Time.realtimeSinceStartup + 1f;
                    Type lt = FindTypeAny("GUI_StartingLineupWindow");
                    if (lt != null) foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(lt)) { Component c = o as Component; if (c != null && c.gameObject.scene.IsValid()) { sbLu = c; sbLuHaveScale = false; break; } }
                }
            }
            bool lineup = false;
            if (sbLu != null)
            {
                Component lcg = XGet(sbLu, "mainWindow_CG") as Component;
                if (lcg != null)
                {
                    Transform lt2 = lcg.transform;
                    if (!sbLuHaveScale) { sbLuScale = lt2.localScale; sbLuHaveScale = true; sbLuZeroed = false; }
                    if (sbLuOn) { if (!sbLuZeroed && lt2.localScale != Vector3.zero) sbLuScale = lt2.localScale; if (lt2.localScale != Vector3.zero) lt2.localScale = Vector3.zero; sbLuZeroed = true; }
                    else if (sbLuZeroed) { lt2.localScale = sbLuScale; sbLuZeroed = false; }
                }
                Component lcv = XGet(sbLu, "mainWindow_Canvas") as Component;
                if (lcv != null)
                {
                    PropertyInfo len = lcv.GetType().GetProperty("enabled");
                    if (len != null) { bool on = (bool)len.GetValue(lcv, null); if (on == sbLuOn) len.SetValue(lcv, !sbLuOn, null); }
                }
                if (sbLuOn) { object lv = XCall(sbLu, "IsVisible"); lineup = lv is bool && (bool)lv; }
            }


            // the injury popup: its own canvas is hidden, its words go in the bar
            bool inj = false;
            if (sbInj == null || sbInj.gameObject == null)
            {
                sbInj = null; sbInjSeenOffI = false; sbInjSeenOffR = false;
                if (sbInjOn && Time.realtimeSinceStartup >= sbInjNextFind)
                {
                    sbInjNextFind = Time.realtimeSinceStartup + 1f;
                    Type it = FindTypeAny("GUI_InjuryPopup");
                    if (it != null) foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(it)) { Component c = o as Component; if (c != null && c.gameObject.scene.IsValid()) { sbInj = c; break; } }
                }
            }
            if (sbInj != null)
            {
                Component icv = XGet(sbInj, "mainWindow_Canvas") as Component;
                if (icv != null) { PropertyInfo ien = icv.GetType().GetProperty("enabled"); if (ien != null) { bool on = (bool)ien.GetValue(icv, null); if (on == sbInjOn) ien.SetValue(icv, !sbInjOn, null); } }
                if (sbInjOn)
                {
                    GameObject ig = XGet(sbInj, "injuredPlayerPopup_GO") as GameObject, rg = XGet(sbInj, "returningPlayerPopup_GO") as GameObject;
                    string dm = "#9AA3AD";
                    // the game's prefab placeholder is on until the first real injury: only trust a strip that has been seen switched off before it switched on
                    if (ig == null || !ig.activeInHierarchy) sbInjSeenOffI = true;
                    if (rg == null || !rg.activeInHierarchy) sbInjSeenOffR = true;
                    string injNm = SbT(sbInj, "injuredPlayerName_Txt");
                    if (ig != null && ig.activeInHierarchy && !sbInjSeenOffI && sbInjPh == null) sbInjPh = injNm;
                    if (ig != null && ig.activeInHierarchy && injNm != sbInjLogged) { sbInjLogged = injNm; Logger.LogInfo("SCOREBUG statbar: injury strip active name='" + injNm + "' seenOff=" + sbInjSeenOffI + " placeholder='" + sbInjPh + "'"); }
                    if (ig != null && ig.activeInHierarchy && (sbInjSeenOffI || (sbInjPh != null && injNm != sbInjPh)) && injNm.Length > 0)
                    {
                        string ret = SbT(sbInj, "injuredExpectedReturn_Txt");
                        sbInjText = "<color=#FF6A4D><b>INJURY</b></color>   <b>" + SbT(sbInj, "injuredPlayerPosAndNumber_Txt") + "</b>   <b>" + SbT(sbInj, "injuredPlayerName_Txt") + "</b>   <color=" + dm + ">" + SbT(sbInj, "injuredPlayerInjury_Txt") + "</color>" + (ret.Length > 0 ? "   <b>" + ret + "</b>" : "");
                        sbInjLogo = XGet(sbInj, "injuredPlayerLogo_Img") as Component; sbInjBg = XGet(sbInj, "injuredPlayerBackground_Img") as Component; inj = true;
                    }
                    else if (rg != null && rg.activeInHierarchy && sbInjSeenOffR && SbT(sbInj, "returningPlayerName_Txt").Length > 0)
                    {
                        sbInjText = "<color=#4DD67A><b>RETURNS</b></color>   <b>" + SbT(sbInj, "returningPlayerPosAndNumber_Txt") + "</b>   <b>" + SbT(sbInj, "returningPlayerName_Txt") + "</b>";
                        sbInjLogo = XGet(sbInj, "returningPlayerLogo_Img") as Component; sbInjBg = XGet(sbInj, "returningPlayerBackground_Img") as Component; inj = true;
                    }
                    sbInjKey = inj ? sbInjText : "";
                }
            }
            // the penalty window: hide only its read-only information half
            bool pen = false; object penTeam = null; string penAbbr = "";
            if (sbPen == null || sbPen.gameObject == null)
            {
                sbPen = null; sbPenInfo = null; sbPenDec = null; sbPenLayout = false; sbPenDecSaved = false;
                if (Time.realtimeSinceStartup >= sbPenNextFind)
                {
                    sbPenNextFind = Time.realtimeSinceStartup + 1f;
                    Type pty = FindTypeAny("GUI_Penalties");
                    if (pty != null) foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(pty)) { Component c = o as Component; if (c != null && c.gameObject.scene.IsValid()) { sbPen = c; break; } }
                }
            }
            if (sbPen != null)
            {
                if (sbPenInfo == null) { Component pcg2 = XGet(sbPen, "mainWindow_CG") as Component; if (pcg2 != null) sbPenInfo = XChild(pcg2.transform, "Penalty Information"); }
                if (sbPenInfo != null)
                {
                    if (!sbPenHaveScale) { sbPenScale = sbPenInfo.localScale; sbPenHaveScale = true; sbPenZeroed = false; }
                    if (sbPenOn) { if (!sbPenZeroed && sbPenInfo.localScale != Vector3.zero) sbPenScale = sbPenInfo.localScale; if (sbPenInfo.localScale != Vector3.zero) sbPenInfo.localScale = Vector3.zero; sbPenZeroed = true; }
                    else if (sbPenZeroed) { sbPenInfo.localScale = sbPenScale; sbPenZeroed = false; }
                }
                // the accept / decline panel: lifted to sit centred just above the bar (it keeps all of its own buttons and behaviour)
                if (sbPenDec == null) { Component pcg3 = XGet(sbPen, "mainWindow_CG") as Component; if (pcg3 != null) sbPenDec = XChild(pcg3.transform, "Penalty Decision"); }
                if (sbPenDec != null)
                {
                    if (!sbPenDecSaved) { sbPenDecOrig = GetV2(sbPenDec, "anchoredPosition"); sbPenDecSaved = true; }
                    if (sbPenOn && sbPenMove)
                    {
                        if (!sbPenLayout) { SbPenCompact(sbPenDec); sbPenLayout = true; }
                        float pw = Math.Min(Math.Max(sbRootW, 760f), 1500f);          // as wide as the bar above it
                        Vector2 psz = GetV2(sbPenDec, "sizeDelta");
                        if (Math.Abs(psz.x - pw) > 0.5f || Math.Abs(psz.y - 46f) > 0.5f) SetV2(sbPenDec, "sizeDelta", new Vector2(pw, 46f));
                        // sit exactly on top of the bar, wherever the score block was lifted to: measure the bar's top edge in the panel's own coordinates
                        float px = (1920f - pw) / 2f, py = sbPenY;
                        if (sbRoot != null && sbPenDec.parent != null)
                        {
                            Vector3 wp = sbRoot.transform.position;
                            Vector3 top = new Vector3(wp.x, wp.y + sbH * sbRoot.transform.lossyScale.y, wp.z);
                            Vector3 lp = sbPenDec.parent.InverseTransformPoint(top);
                            float parentW = GetV2(sbPenDec.parent, "sizeDelta").x; if (parentW < 100f) parentW = 1920f;
                            px = lp.x + parentW / 2f - pw / 2f; py = lp.y + 4f;
                        }
                        XPos(sbPenDec, new Vector2(px, py)); sbPenDecMoved = true;
                    }
                }
                if (sbPenOn)
                {
                    object pv = XCall(sbPen, "IsVisible");
                    string pwhat = SbT(sbPen, "penaltyCommitted_Txt").ToUpperInvariant().Trim();
                    // a team penalty (delay of game, too many men...) has no player: the bar still shows, just without a name
                    pen = pv is bool && (bool)pv && pwhat.Length > 0 && pwhat != "HOLDING 15 YARDS - AGAINST THE DEFENSE";
                    if (pen)
                    {
                        // the penalised team = the one that is not choosing
                        if (sbGs == null || sbGs.gameObject == null)
                        {
                            sbGs = null;
                            if (Time.realtimeSinceStartup >= sbGsNextFind)
                            {
                                sbGsNextFind = Time.realtimeSinceStartup + 1f;
                                Type gt = FindTypeAny("GameSetupManager");
                                if (gt != null) foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(gt)) { Component c = o as Component; if (c != null && c.gameObject.scene.IsValid()) { sbGs = c; break; } }
                            }
                        }
                        string dec = XGet(sbPen, "decidingTeamID") as string;
                        if (sbGs != null && dec != null)
                            foreach (string f in new string[] { "homeTeamData", "awayTeamData" })
                            {
                                object t = XGet(sbGs, f); string id = t == null ? null : XGet(t, "TeamID") as string;
                                if (t != null && id != null && id != dec) penTeam = t;
                            }
                        string wAbbr = ""; { string w = SbT(sbPen, "waiting_Txt").Trim(); int sp = w.IndexOf(' '); if (sp > 0 && w.ToUpperInvariant().EndsWith("WAITING")) wAbbr = w.Substring(0, sp).ToUpperInvariant(); }
                        if (penTeam == null) { object pt0 = SbTeamIn(XGet(sbPen, "penalizedPlayer")); if (pt0 == null) pt0 = SbTeamIn(XGet(sbPen, "penalty")); if (pt0 != null && (wAbbr.Length == 0 || XAbbr(pt0).ToUpperInvariant() == wAbbr)) penTeam = pt0; }   // the penalised player knows his own team
                        if (penTeam == null && wAbbr.Length > 0) penTeam = SbTeamByAbbr(wAbbr);     // the game's own footer names the penalised team ("SB WAITING"): find that team directly
                        penAbbr = penTeam != null ? XAbbr(penTeam) : wAbbr;
                        if (!sbPenTeamDump) { sbPenTeamDump = true; object pdv = XGet(sbPen, "penalizedPlayer"); if (pdv != null) { StringBuilder dm = new StringBuilder(); foreach (MemberInfo mi in pdv.GetType().GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)) if (mi.Name.ToLowerInvariant().Contains("team")) dm.Append(mi.MemberType + ":" + mi.Name + " "); Logger.LogInfo("SCOREBUG statbar: PlayerData team members: " + dm); } }
                        if (sbPenLogKey != penAbbr + "|" + (penTeam != null) + "|" + (sbGs != null)) { sbPenLogKey = penAbbr + "|" + (penTeam != null) + "|" + (sbGs != null); Logger.LogInfo("SCOREBUG statbar: penalty team=" + penAbbr + " found=" + (penTeam != null) + " setupMgr=" + (sbGs != null) + " deciding=" + dec); }
                    }
                }
            }

            // is the game showing one of its popups right now?  (never during live play)
            object choice = XGet(sbMgr, "popWindowChoice");
            string cs = choice == null ? "OFF" : choice.ToString().ToUpperInvariant();
            object vis = XCall(sbMgr, "IsVisible");
            sbChoice = cs;   // note: OFF here means "offensive player" (not "popup off"); the game's own IsVisible() says whether a popup is up
            bool gameShow = cs != "NONE" && cs != "" && !(vis is bool && !(bool)vis);
            bool drive = SbActive(sbMgr, "driveStats_GO") && !SbActive(sbMgr, "playerStats_GO");
            bool player = SbActive(sbMgr, "playerStats_GO");
            if (!drive && !player) gameShow = false;
            if (player)
            {
                // the game's prefab text ("99 OLB HINGLE MCCRINGLEBERRY 000 TKL") is what the window holds until it is filled in: never show that
                string pn = SbT(sbMgr, "playerName_Txt").ToUpperInvariant();
                if (XGet(sbMgr, "playerData") == null || pn.Length == 0 || pn.Contains("MCCRINGLEBERRY")) gameShow = false;
            }
            if (lineup) { gameShow = true; drive = false; player = false; }
            if (inj) { gameShow = true; drive = false; player = false; lineup = false; }
            if (pen) { gameShow = true; drive = false; player = false; lineup = false; inj = false; }
            SbLog("pen=" + pen + " lu=" + lineup + " choice=" + cs + " visible=" + (vis == null ? "?" : vis.ToString()) + " drive=" + drive + " player=" + player + " pd=" + (XGet(sbMgr, "playerData") != null) + " name=" + SbT(sbMgr, "playerName_Txt") + " pos=" + SbT(sbMgr, "playerPosition_Txt") + " qb=" + SbActive(sbMgr, "qbStatsSection_GO") + " off=" + SbActive(sbMgr, "offensiveStatsSection_GO") + " def=" + SbActive(sbMgr, "defensiveStatsSection_GO"));

            object team = pen ? penTeam : (lineup ? XGet(sbLu, "teamData") : XGet(sbMgr, "teamData"));
            if (inj) team = null;
            SbSeeTeam(team);
            if (!pen && !lineup && drive)
            {
                // who really had the ball: the scorer if somebody scored; otherwise the team that no longer has it if possession flipped; otherwise the team that has it
                // the owner is decided each time the summary is shown (while it is not showing, the last decision is dropped): a team latched for one drive must not follow into the next one
                if (!gameShow) { sbDriveLatched = false; sbDriveTeam = null; sbDriveMirrorSide = 0; sbDriveHide = false; }
                if (gameShow && (!sbDriveLatched || sbDriveTeam == null))
                {
                    object ot = null; string cur = team == null ? "" : XAbbr(team).ToUpperInvariant(); string why = "";
                    int owner = 0;
                    if (sbSide != 0)
                    {
                        if (sbScoredSide != 0) { owner = sbScoredSide; why = "scored"; }
                        else if (sbFlipped) { owner = sbFlipFrom != 0 ? sbFlipFrom : (sbSide == 1 ? 2 : 1); why = "flipped"; }     // the team that had the ball before the first change of hands, even if it came back (muffed punt)
                        else { owner = sbSide; why = "same"; }
                    }
                    string oa = owner == 1 ? sbHomeAbbr : owner == 2 ? sbAwayAbbr : "";
                    if (sbDriveFlip && oa.Length > 0 && oa != cur) { ot = SbTeamByAbbr(oa); }
                    else if (sbDriveFlip && cur.Length > 0 && cur == sbLastDriveAbbr && owner == 0) { if (sbTeamA != null && XAbbr(sbTeamA) != cur) ot = sbTeamA; else if (sbTeamB != null && XAbbr(sbTeamB) != cur) ot = sbTeamB; }
                    sbDriveTeam = ot != null ? ot : team;
                    sbDriveLatched = team != null;
                    // the owner's team data could not be found: copy that side's logo and colour from the game's bottom scorebug instead
                    sbDriveMirrorSide = (ot == null && owner != 0 && oa.Length > 0 && oa != cur && sbSc != null) ? owner : 0; sbDriveMirrorAbbr = sbDriveMirrorSide > 0 ? oa : "";
                    if (sbDriveTeam != null)
                    {
                        Logger.LogInfo("SCOREBUG statbar: drive summary game-team=" + cur + " side=" + sbSide + " why=" + why + " owner=" + oa + " using=" + (sbDriveMirrorSide > 0 ? oa + " (scorebug copy)" : XAbbr(sbDriveTeam)) + (ot != null ? " (changed)" : ""));
                        sbLastDriveAbbr = sbDriveMirrorSide > 0 ? oa : XAbbr(sbDriveTeam);
                    }
                    sbDriveHide = sbHideTurnover && why == "flipped";      // a drive that ended with the other team getting the ball (punt, turnover, missed kick ...): no summary
                    if (sbDriveHide) Logger.LogInfo("SCOREBUG statbar: drive summary hidden (change of possession)");
                    sbFlipped = false; sbScoredSide = 0;       // consumed
                }
                if (sbDriveTeam != null) team = sbDriveTeam;
                if (sbDriveMirrorSide > 0) team = null;
                if (sbDriveHide) gameShow = false;
                if (false && !sbDriveMembersLogged && sbMgr != null)
                {
                    sbDriveMembersLogged = true; StringBuilder dm = new StringBuilder();
                    for (Type c = sbMgr.GetType(); c != null && c != typeof(object) && !(c.Namespace ?? "").StartsWith("UnityEngine"); c = c.BaseType)
                        foreach (FieldInfo f in c.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                            if (f.FieldType.Name.IndexOf("Team", StringComparison.OrdinalIgnoreCase) >= 0 || f.Name.IndexOf("team", StringComparison.OrdinalIgnoreCase) >= 0 || f.Name.IndexOf("drive", StringComparison.OrdinalIgnoreCase) >= 0 && !f.FieldType.Name.StartsWith("TMP") && !f.FieldType.Name.StartsWith("Game"))
                            { object v = null; try { v = f.GetValue(sbMgr); } catch { } string vs = v == null ? "null" : (XAbbr(v).Length > 0 ? "abbr " + XAbbr(v) : v.GetType().Name); dm.Append(f.FieldType.Name + " " + f.Name + "=" + vs + "; "); }
                    Logger.LogInfo("SCOREBUG statbar: popup manager team/drive members: " + dm);
                }
            }
            else if (!drive) { sbDriveLatched = false; sbDriveTeam = null; sbDriveMirrorSide = 0; sbDriveHide = false; }
            string tk = team == null ? (sbDriveMirrorSide > 0 ? sbDriveMirrorAbbr : "") : XAbbr(team);
            string key = pen ? "X|" + tk : inj ? "I|" + sbInjKey : lineup ? "L|" + tk : (drive ? "D" : "P") + "|" + cs + "|" + tk + "|" + (player ? SbT(sbMgr, "playerName_Txt") : "");
            float dt = Time.unscaledDeltaTime;
            if (!gameShow) sbShownKey = "";
            else if (key != sbShownKey && sbState != 1)
            {
                sbShownKey = key; sbState = 1; sbHoldEnd = 0f;      // new popup: slide up
                if (sbRoot == null || sbParent != cg.transform) SbBuild(cg.transform, sbMgr);
            }
            if (sbRoot == null || sbBar == null || sbTxt == null) return;
            if (!gameShow && sbState != 0 && sbState != 3) sbState = 3;                                         // live play: slide away at once
            float step = sbAnim > 0.01f ? dt / sbAnim : 1f;
            if ((lineup || pen || inj) && sbState == 2) sbHoldEnd = Time.realtimeSinceStartup + 1f;                              // lineup: stay up for as long as the game shows its strip
            if (sbState == 1) { sbT += step; if (sbT >= 1f) { sbT = 1f; sbState = 2; sbHoldEnd = Time.realtimeSinceStartup + sbHold; } }
            else if (sbState == 2) { if (Time.realtimeSinceStartup >= sbHoldEnd) sbState = 3; }
            else if (sbState == 3) { sbT -= step; if (sbT <= 0f) { sbT = 0f; sbState = 0; } }
            if (sbState == 0) { if (sbRoot.activeSelf) sbRoot.SetActive(false); return; }
            if (!sbRoot.activeSelf) sbRoot.SetActive(true);
            float e = 1f - (1f - sbT) * (1f - sbT) * (1f - sbT);       // ease-out
            SetV2(sbBar, "anchoredPosition", new Vector2(0f, -sbH * (1f - e)));

            if (!gameShow) return;      // sliding away: keep exactly what was on screen (otherwise the bar briefly flashes the game's stale popup text on the way down)
            string text;
            if (pen) { string pt3 = SbPenalty(sbPen, penAbbr); if (pt3.Length > 0) sbPenText = pt3; text = sbPenText; }
            else if (inj) { text = sbInjText; sbLuText = ""; }
            else if (lineup) { string lt3 = SbLineup(sbLu); if (lt3.Length > 0) sbLuText = lt3; text = sbLuText; }
            else { text = drive ? SbDrive(sbMgr) : SbPlayer(sbMgr); sbLuText = ""; }
            if (!pen) sbPenText = "";
            if (text.Length == 0) text = sbLastText;
            if (text != sbLastText)
            {
                sbLastText = text;
                SetTextOf(sbTxt, text);
                float boxW = sbH * 1.4f;
                PropertyInfo fsz = sbTxt.GetType().GetProperty("fontSize");
                if (fsz != null) fsz.SetValue(sbTxt, sbSize, null);
                float tw = PrefWidth(sbTxt);
                float maxTw = (pen && !sbPenDecMoved) ? 1180f : 1500f;     // penalty: the game's accept / decline panel owns the left ~630 px, so the bar gets less room
                if (tw > maxTw && fsz != null) { fsz.SetValue(sbTxt, sbSize * maxTw / tw, null); tw = PrefWidth(sbTxt); }      // long text: shrink to fit the screen
                SetV2(sbTxt.transform, "sizeDelta", new Vector2(tw + 6f, sbH));
                sbRootW = boxW + 16f + tw + 22f;
                SetV2(sbRoot.transform, "sizeDelta", new Vector2(sbRootW, sbH));
            }
            // penalty: slide the bar right so it never goes under the accept / decline panel (its right edge is 616 canvas units from the left)
            { float off = (pen && !sbPenDecMoved) ? Math.Max(0f, 632f - (960f - sbRootW / 2f)) : 0f; XPos(sbRoot.transform, new Vector2(off, 10f + sbGap)); }
            Component srcImg = inj ? sbInjBg : lineup ? null : XGet(sbMgr, drive ? "driveStats_TeamBackground_Img" : "playerStats_TeamBackground_Img") as Component;
            Color tc = srcImg != null ? GetColor(srcImg) : new Color(0.3f, 0.3f, 0.3f, 1f);
            if (pen && team == null && sbPen != null) { Component pbg = XGet(sbPen, "infoLogoBackground_Img") as Component; if (pbg != null) tc = GetColor(pbg); }
            if (team != null) { object pc = XCall(team, "GetPrimaryColor"); if (pc != null) tc = XToColor(pc); }     // the game's own bg image is white (it is tinted another way), so use the team colour itself
            tc.a = 1f;
            if (sbBoxImg != null && Differs(GetColor(sbBoxImg), tc)) SetColor(sbBoxImg, tc);
            if (sbLine != null && Differs(GetColor(sbLine), tc)) SetColor(sbLine, tc);
            if (sbDriveMirrorSide > 0 && !pen && !lineup && sbSc != null) { Component dbg = XGet(sbSc, sbDriveMirrorSide == 1 ? "homeBackground_Img" : "awayBackground_Img") as Component; if (dbg != null) { Color dc = GetColor(dbg); dc.a = 1f; if (sbBoxImg != null && Differs(GetColor(sbBoxImg), dc)) SetColor(sbBoxImg, dc); if (sbLine != null && Differs(GetColor(sbLine), dc)) SetColor(sbLine, dc); } }
            bool mirrorLogo = (inj && sbInjLogo != null) || (pen && team == null && sbPen != null) || (sbDriveMirrorSide > 0 && !pen && !lineup && sbSc != null);
            if (sbLogo != null) { bool wantLogo = team != null; if (sbLogo.gameObject.activeSelf != wantLogo) sbLogo.gameObject.SetActive(wantLogo); }   // never show another team's logo
            SbMirrorLogo(mirrorLogo, !mirrorLogo ? null : (inj ? sbInjLogo : pen ? XGet(sbPen, "infoLogo_Img") as Component : XGet(sbSc, sbDriveMirrorSide == 1 ? "homeLogo_Img" : "awayLogo_Img") as Component), inj ? sbInjKey : pen ? penAbbr : sbDriveMirrorAbbr);
            if (tk != sbLastTeam && sbLogo != null && team != null) { sbLastTeam = tk; XCall(sbLogo, "Set", team); }
        }


        // ---- possession + score watcher (the game's bottom scorebug): drive summaries are filed under whoever has the ball NOW, which after a punt / turnover is the wrong team
        Component sbSc; float sbScNextFind; int sbSide, sbScoreH = -1, sbScoreA = -1, sbScoredSide; bool sbFlipped; string sbHomeAbbr = "", sbAwayAbbr = "", sbDd = ""; float sbFlipTime, sbScoreTime; int sbFlipFrom;
        static int SbScoreOf(Component t) { if (t == null) return -1; string x = SbTxtOf(t); int v; return int.TryParse(x.Trim(), out v) ? v : -1; }
        static string SbTxtOf(Component t) { PropertyInfo p = t == null ? null : t.GetType().GetProperty("text"); return p == null ? "" : ((p.GetValue(t, null) as string) ?? ""); }
        static bool SbOn(object go, object img)
        {
            GameObject g = go as GameObject; if (g == null || !g.activeInHierarchy) return false;
            Component im = img as Component; if (im == null) return true;
            PropertyInfo en = im.GetType().GetProperty("enabled"); if (en != null && en.GetValue(im, null) is bool && !(bool)en.GetValue(im, null)) return false;
            return true;
        }
        bool hidePersonnel = true; Vector3 persScale; bool persHave;
        void SbPoll()
        {
            if (sbSc == null || sbSc.gameObject == null)
            {
                sbSc = null;
                if (Time.realtimeSinceStartup < sbScNextFind) return;
                sbScNextFind = Time.realtimeSinceStartup + 1f;
                Type st = FindTypeAny("ScoreclockManager"); if (st == null) return;
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(st)) { Component c = o as Component; if (c != null && c.gameObject.scene.IsValid()) { sbSc = c; break; } }
                if (sbSc == null) return;
            }
            // the game's personnel popup (formation summary) is switched off by shrinking it to nothing
            { Component pp = XGet(sbSc, "personnelPopup_CG") as Component;
              if (pp != null) { Transform pt = pp.transform; if (!persHave) { persScale = pt.localScale; if (persScale == Vector3.zero) persScale = new Vector3(1f, 1f, 1f); persHave = true; }
                  if (hidePersonnel) { if (pt.localScale != Vector3.zero) { persScale = pt.localScale; pt.localScale = Vector3.zero; } }
                  else if (pt.localScale == Vector3.zero) pt.localScale = persScale; } }
            bool h = SbOn(XGet(sbSc, "homePossessionIndicator_GO"), XGet(sbSc, "homePossessionIndicator_Img"));
            bool a = SbOn(XGet(sbSc, "awayPossessionIndicator_GO"), XGet(sbSc, "awayPossessionIndicator_Img"));
            int side = h && !a ? 1 : a && !h ? 2 : 0;
            int sh = SbScoreOf(XGet(sbSc, "homeScore_Txt") as Component), sa = SbScoreOf(XGet(sbSc, "awayScore_Txt") as Component);
            string ha = SbTxtOf(XGet(sbSc, "homeTeam_Txt") as Component).Trim().ToUpperInvariant(), aa = SbTxtOf(XGet(sbSc, "awayTeam_Txt") as Component).Trim().ToUpperInvariant();
            if (ha.Length > 0) sbHomeAbbr = ha; if (aa.Length > 0) sbAwayAbbr = aa;
            // a completed play (the down & distance text changing) more than a few seconds after a flip / score retires that flip / score: a summary after it is a mid-drive one for the team the game names
            { string dd = SbTxtOf(XGet(sbSc, "downAndDistance_Txt") as Component).Trim(); float now0 = Time.realtimeSinceStartup;
              if (dd.Length > 0 && dd != sbDd)
              {
                  if (sbFlipped && now0 - sbFlipTime > 6f) sbFlipped = false;
                  if (sbScoredSide != 0 && now0 - sbScoreTime > 6f) sbScoredSide = 0;
                  sbDd = dd;
              } }
            if (sh >= 0 && sbScoreH >= 0 && sh > sbScoreH) { sbScoredSide = 1; sbScoreTime = Time.realtimeSinceStartup; }
            if (sa >= 0 && sbScoreA >= 0 && sa > sbScoreA) { sbScoredSide = 2; sbScoreTime = Time.realtimeSinceStartup; }
            if (sh >= 0 && sbScoreH > sh || sa >= 0 && sbScoreA > sa) { sbScoredSide = 0; sbFlipped = false; sbSide = 0; }     // new match: start over
            if (sh >= 0) sbScoreH = sh; if (sa >= 0) sbScoreA = sa;
            if (side != 0 && sbSide != 0 && side != sbSide) { if (!sbFlipped) sbFlipFrom = sbSide; sbFlipped = true; sbFlipTime = Time.realtimeSinceStartup; sbScoredSide = 0; Logger.LogInfo("SCOREBUG poss: " + (sbSide == 1 ? sbHomeAbbr : sbAwayAbbr) + " -> " + (side == 1 ? sbHomeAbbr : sbAwayAbbr) + " score " + sh + "-" + sa); }
            if (side != 0) sbSide = side;
        }


        // ================================================================ PREVIOUS PLAY WINDOWS (GUI_PreviousPlayWindow, one per side) ================================================================
        // The game draws them on the left / right edge of the screen, underneath the play-selection panels. Shift them up into the open field area (config prevplay_dx / prevplay_dy / prevplay_scale).
        bool ppOn = true, ppErrOnce; float ppDx, ppDy = float.NaN, ppScale = 1f, ppNextFind, ppAutoLogged;
        readonly List<Component> ppWins = new List<Component>(); readonly List<Vector2> ppOrig = new List<Vector2>(); readonly List<Vector3> ppOrigScale = new List<Vector3>(); readonly List<bool> ppLogged = new List<bool>();

        static void PpLog(BepInEx.Logging.ManualLogSource log, Transform t, int depth, StringBuilder sb)
        {
            if (t == null || depth > 3) return;
            Vector2 ap = GetV2(t, "anchoredPosition"), sd = GetV2(t, "sizeDelta"), amin = GetV2(t, "anchorMin"), amax = GetV2(t, "anchorMax");
            Vector3 wp = t.position;
            sb.Append(new string(' ', depth * 2) + t.name + " ap=" + ap + " size=" + sd + " anchors=" + amin + "-" + amax + " world=" + wp + " active=" + t.gameObject.activeSelf + "\n");
            for (int i = 0; i < t.childCount; i++) PpLog(log, t.GetChild(i), depth + 1, sb);
        }

        void UpdatePrevPlay()
        {
            if (!ppOn) return;
            if (Time.realtimeSinceStartup >= ppNextFind && (ppWins.Count == 0 || ppWins[0] == null || ppWins[0].gameObject == null))
            {
                ppNextFind = Time.realtimeSinceStartup + 2f;
                ppWins.Clear(); ppOrig.Clear(); ppOrigScale.Clear(); ppLogged.Clear();
                Type pt = FindTypeAny("GUI_PreviousPlayWindow");
                if (pt == null) return;
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(pt))
                {
                    Component c = o as Component; if (c == null || !c.gameObject.scene.IsValid()) continue;
                    Component cg0 = XGet(c, "mainWindow_CG") as Component; if (cg0 == null) continue;
                    ppWins.Add(c); ppOrig.Add(GetV2(cg0.transform, "anchoredPosition")); ppOrigScale.Add(cg0.transform.localScale); ppLogged.Add(false);
                }
                if (ppWins.Count > 0) Logger.LogInfo("SCOREBUG prevplay: found " + ppWins.Count + " window(s)");
            }
            for (int i = 0; i < ppWins.Count; i++)
            {
                Component w = ppWins[i]; if (w == null || w.gameObject == null) continue;
                Component cg = XGet(w, "mainWindow_CG") as Component; if (cg == null) continue;
                Transform t = cg.transform;
                float dyUse = ppDy;
                if (float.IsNaN(dyUse))
                {
                    // the play-selection panel hangs 791 canvas units above the canvas bottom; the card (about 266 units tall, top 159 units above the centre before any shift) goes just above it, and never past the top edge
                    float H = 1080f; Transform rt = t.root; if (rt != null) { float hh = GetV2(rt, "sizeDelta").y; if (hh > 300f) H = hh; }
                    float panelTop = 791f - H / 2f;
                    dyUse = panelTop + 12f + 107f;
                    float maxDy = H / 2f - 6f - 159f; if (dyUse > maxDy) dyUse = maxDy;
                    if (Math.Abs(ppAutoLogged - dyUse) > 0.5f) { ppAutoLogged = dyUse; Logger.LogInfo("SCOREBUG prevplay: canvas height " + H + " -> auto offset " + dyUse); }
                }
                Vector2 want = new Vector2(ppOrig[i].x + ppDx, ppOrig[i].y + dyUse);
                Vector2 cur = GetV2(t, "anchoredPosition");
                if (Math.Abs(cur.x - want.x) > 0.5f || Math.Abs(cur.y - want.y) > 0.5f) XPos(t, want);
                Vector3 os = ppOrigScale[i]; Vector3 ws = new Vector3(os.x * ppScale, os.y * ppScale, os.z);
                if (t.localScale != ws) t.localScale = ws;
                if (!ppLogged[i] && w.gameObject.activeInHierarchy)
                {
                    ppLogged[i] = true; StringBuilder sb = new StringBuilder();
                    sb.Append("SCOREBUG prevplay: layout of '" + t.name + "' (original ap=" + ppOrig[i] + ", now " + want + ")\n");
                    PpLog(Logger, t, 0, sb);
                    Logger.LogInfo(sb.ToString());
                }
            }
        }

        // ================================================================ QUARTER BANNER (END OF 1ST, HALFTIME, OVERTIME ...) ================================================================
        // The game's full-width banner is hidden; for as long as the game would have shown it, the scoreboard's quarter + clock are swapped for the same words ("END 1ST") in their spot.
        bool qbOn = true, qbCompact, qbErrOnce; Component qbWin, qbOverlay; float qbNextFind; Vector3 qbScale; bool qbHaveScale; string qbLastText = ""; float qbShowSince;

        static void QbSetEnabled(Component c, bool on)
        {
            if (c == null) return;
            PropertyInfo en = c.GetType().GetProperty("enabled");
            if (en != null && (bool)en.GetValue(c, null) != on) en.SetValue(c, on, null);
        }

        static bool QbBounds(Transform t, ref Vector3 mn, ref Vector3 mx, ref bool first)
        {
            if (t == null) return false;
            MethodInfo m = t.GetType().GetMethod("GetWorldCorners", new Type[] { typeof(Vector3[]) });
            if (m == null) return false;
            Vector3[] c = new Vector3[4];
            m.Invoke(t, new object[] { c });
            foreach (Vector3 v in c)
            {
                if (first) { mn = v; mx = v; first = false; continue; }
                mn = new Vector3(Math.Min(mn.x, v.x), Math.Min(mn.y, v.y), mn.z); mx = new Vector3(Math.Max(mx.x, v.x), Math.Max(mx.y, v.y), mx.z);
            }
            return true;
        }

        void UpdateQuarterBanner()
        {
            if (qbWin == null || qbWin.gameObject == null)
            {
                qbWin = null;
                if (Time.realtimeSinceStartup < qbNextFind) return;
                qbNextFind = Time.realtimeSinceStartup + 1f;
                Type qt0 = FindTypeAny("GUI_QuarterWindow");
                if (qt0 == null) return;
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(qt0)) { Component c = o as Component; if (c != null && c.gameObject.scene.IsValid()) { qbWin = c; qbHaveScale = false; break; } }
                if (qbWin == null) return;
            }
            Component cg = XGet(qbWin, "mainWindow_CG") as Component;
            Component cv = XGet(qbWin, "mainWindow_Canvas") as Component;
            Component qT = GetC("quarter_Txt"), cT = GetC("gameClock_Txt");
            // hide the game's banner (scale + canvas); its own fade (alpha) is left alone, and tells us when it is "showing"
            if (cg != null)
            {
                Transform bt = cg.transform;
                if (!qbHaveScale) { qbScale = bt.localScale; if (qbScale == Vector3.zero) qbScale = new Vector3(1f, 1f, 1f); qbHaveScale = true; }
                if (qbOn) { if (bt.localScale != Vector3.zero) { if (bt.localScale != Vector3.zero) qbScale = bt.localScale; bt.localScale = Vector3.zero; } }
                else if (bt.localScale == Vector3.zero) bt.localScale = qbScale;
            }
            if (cv != null) QbSetEnabled(cv, !qbOn);
            if (!qbOn) { if (qbCompact) { QbSetEnabled(qT, true); QbSetEnabled(cT, true); if (qbOverlay != null) qbOverlay.gameObject.SetActive(false); qbCompact = false; } return; }
            if (qT == null || cT == null) return;

            bool show = false; float alpha = 0f;
            if (cg != null) { PropertyInfo ap = cg.GetType().GetProperty("alpha"); if (ap != null) alpha = Convert.ToSingle(ap.GetValue(cg, null)); }
            string txt = SbT(qbWin, "announcementText").Trim().ToUpperInvariant();
            show = alpha > 0.02f && txt.Length > 0 && qbWin.gameObject.activeInHierarchy;
            if (!show && refTwoBannerUntil > Time.realtimeSinceStartup) { show = true; txt = "TWO MINUTE WARNING"; }
            if (show != (qbLastText.Length > 0)) Logger.LogInfo("SCOREBUG quarter: banner " + (show ? "showing '" + txt + "'" : "gone") + " alpha=" + alpha);
            qbLastText = show ? txt : "";
            // safety: a banner never stays up this long; if "showing" never ends, the alpha test is not how this game hides it - leave the scoreboard alone
            if (show) { if (qbShowSince == 0f) qbShowSince = Time.realtimeSinceStartup; if (Time.realtimeSinceStartup - qbShowSince > 20f) { qbOn = false; Logger.LogWarning("SCOREBUG quarter: banner 'showing' for 20 s - feature switched off for this session"); show = false; } }
            else qbShowSince = 0f;

            if (!show)
            {
                if (qbCompact) { QbSetEnabled(qT, true); QbSetEnabled(cT, true); if (qbOverlay != null) qbOverlay.gameObject.SetActive(false); qbCompact = false; }
                return;
            }
            // the words for the scoreboard: "END OF 1ST" -> "END 1ST", anything else as the game says it
            string say = txt.Replace("END OF ", "END ");
            if (qbOverlay == null || qbOverlay.gameObject == null)
            {
                MethodInfo inst = typeof(UnityEngine.Object).GetMethod("Instantiate", new Type[] { typeof(UnityEngine.Object), typeof(Transform) });
                UnityEngine.Object cl = (UnityEngine.Object)inst.Invoke(null, new object[] { cT.gameObject, cT.transform.parent });
                cl.name = "QuarterBanner (mod)";
                GameObject cg2 = (GameObject)cl; cg2.SetActive(true);
                qbOverlay = XComp(cg2.transform, "TMPro.TMP_Text");
                if (qbOverlay == null) { UnityEngine.Object.Destroy(cg2); return; }
                QbSetEnabled(qbOverlay, true);
                SetV2(cg2.transform, "anchorMin", new Vector2(0.5f, 0.5f)); SetV2(cg2.transform, "anchorMax", new Vector2(0.5f, 0.5f)); SetV2(cg2.transform, "pivot", new Vector2(0.5f, 0.5f));
                NoWrap(qbOverlay);
                PropertyInfo al = qbOverlay.GetType().GetProperty("alignment");
                if (al != null && al.PropertyType.IsEnum) { try { al.SetValue(qbOverlay, Enum.Parse(al.PropertyType, "Center"), null); } catch { } }
                PropertyInfo fsz = qbOverlay.GetType().GetProperty("fontSize"); float baseSize = fsz != null ? Convert.ToSingle(fsz.GetValue(qbOverlay, null)) : 24f;
                PropertyInfo au = qbOverlay.GetType().GetProperty("enableAutoSizing"); if (au != null) au.SetValue(qbOverlay, true, null);
                PropertyInfo mx2 = qbOverlay.GetType().GetProperty("fontSizeMax"); if (mx2 != null) mx2.SetValue(qbOverlay, baseSize, null);
                PropertyInfo mn2 = qbOverlay.GetType().GetProperty("fontSizeMin"); if (mn2 != null) mn2.SetValue(qbOverlay, baseSize * 0.4f, null);
                qbCompact = false;
            }
            Vector3 mn = Vector3.zero, mxv = Vector3.zero; bool first = true;
            QbBounds(qT.transform, ref mn, ref mxv, ref first); QbBounds(cT.transform, ref mn, ref mxv, ref first);
            if (!first)
            {
                Transform ot = qbOverlay.transform;
                float sx = ot.lossyScale.x == 0f ? 1f : ot.lossyScale.x, sy = ot.lossyScale.y == 0f ? 1f : ot.lossyScale.y;
                Vector2 want = new Vector2(Math.Max((mxv.x - mn.x) / sx, 150f), Math.Max((mxv.y - mn.y) / sy, 24f));
                Vector2 cur = GetV2(ot, "sizeDelta");
                if (Math.Abs(cur.x - want.x) > 0.5f || Math.Abs(cur.y - want.y) > 0.5f) SetV2(ot, "sizeDelta", want);
                Vector3 centre = new Vector3((mn.x + mxv.x) / 2f, (mn.y + mxv.y) / 2f, ot.position.z);
                if (ot.position != centre) ot.position = centre;
            }
            if (!qbOverlay.gameObject.activeSelf) qbOverlay.gameObject.SetActive(true);
            PropertyInfo tp = qbOverlay.GetType().GetProperty("text");
            if (tp != null && !string.Equals(tp.GetValue(qbOverlay, null) as string, say)) tp.SetValue(qbOverlay, say, null);
            QbSetEnabled(qT, false); QbSetEnabled(cT, false);
            qbCompact = true;
        }

        void LateUpdate()
        {
            if (!perfOn) { LateUpdateBody(); return; }
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { LateUpdateBody(); } finally { PerfAdd("LateUpdate total (whole mod)", t0); PerfFlush(); }
        }
        void LateUpdateBody()
        {
            if (gfxWant.Count > 0 && Time.realtimeSinceStartup >= gfxNext) { gfxNext = Time.realtimeSinceStartup + 3f; try { GfxApply(); } catch (Exception ex) { if (!gfxErr) { gfxErr = true; Logger.LogWarning("SCOREBUG gfx failed: " + ex.Message); } } }
            if (amcThrottle > 1 && !amcThrDone && refInMatch) { if (amcThrAt < 0f) amcThrAt = Time.realtimeSinceStartup + 8f; else if (Time.realtimeSinceStartup >= amcThrAt) AmcThrottleInstall(); }
            if (perfOn && perfAmc && !amcPerfDone && refInMatch) { if (amcAt < 0f) amcAt = Time.realtimeSinceStartup + 8f; else if (Time.realtimeSinceStartup >= amcAt) AmcPerfInstall(); }
            if (camAnchor && camInst != null) PerfT("CameraAnchor", delegate { CamApply(camInst, "LateUpdate"); });
            if (Time.realtimeSinceStartup >= nextCfgCheck)
            {
                nextCfgCheck = Time.realtimeSinceStartup + 1f;
                try
                {
                    DateTime t = File.GetLastWriteTimeUtc(cfgPath);
                    if (t != cfgTime) { cfgTime = t; LoadConfig(); }
                }
                catch { }
            }
            if (dumpUiPending) { dumpUiPending = false; try { DumpUi(); } catch (Exception ex) { Logger.LogError("SCOREBUG dump_ui failed: " + ex.Message); } }   // works on any screen, even with no score bar
            if (dumpStatic.Length > 0) { string ds = dumpStatic; dumpStatic = ""; try { DumpStatics(ds); } catch (Exception ex) { Logger.LogError("SCOREBUG dump_static failed: " + ex); } }
            if (setClockArg.Length > 0 && sbSc != null) { string sc0 = setClockArg; setClockArg = ""; try { SetClockNow(sc0); } catch (Exception ex) { Logger.LogError("SCOREBUG set_clock failed: " + ex); } }
            if (findMembers.Length > 0) { string fm = findMembers; findMembers = ""; try { FindMembersNow(fm); } catch (Exception ex) { Logger.LogError("SCOREBUG find_members failed: " + ex); } }
            if (findTypes.Length > 0) { string ft = findTypes; findTypes = ""; try { FindTypesNow(ft); } catch (Exception ex) { Logger.LogError("SCOREBUG find_types failed: " + ex); } }
            if (dumpTypes.Length > 0) { string dt = dumpTypes; dumpTypes = ""; try { DumpTypes(dt); } catch (Exception ex) { Logger.LogError("SCOREBUG dump_type failed: " + ex); } }
            try { PT0(); UpdatePrevPlay(); PT1("UpdatePrevPlay"); } catch (Exception ex) { if (!ppErrOnce) { ppErrOnce = true; Logger.LogError("SCOREBUG prevplay: " + ex); } }
            try { PT0(); SbPoll(); PT1("SbPoll"); } catch (Exception ex) { if (!sbErrOnce) { sbErrOnce = true; Logger.LogError("SCOREBUG poll: " + ex); } }
            try { PT0(); UpdateStatBar(); PT1("UpdateStatBar"); } catch (Exception ex) { if (!sbErrOnce) { sbErrOnce = true; Logger.LogError("SCOREBUG statbar: " + ex); } }
            try { PT0(); UpdateQuarterBanner(); PT1("UpdateQuarterBanner"); } catch (Exception ex) { if (!qbErrOnce) { qbErrOnce = true; Logger.LogError("SCOREBUG quarter: " + ex); } }
            try { PT0(); SfxPoll(); PT1("SfxPoll"); } catch (Exception ex) { if (!sfxErrOnce) { sfxErrOnce = true; Logger.LogError("SCOREBUG sfx: " + ex); } }
            try { MicdTick(); } catch { }
            try { PT0(); CelebParamsTick(); PT1("CelebParamsTick"); } catch { }
            try { PT0(); CelebGatherTick(); PT1("CelebGatherTick"); } catch (Exception ex) { if (celebGatherLogs++ < 3) PaLog("gather tick failed: " + ex.Message); }
            try { PT0(); PaPoll(); PT1("PaPoll"); } catch (Exception ex) { if (!paErrOnce) { paErrOnce = true; Logger.LogError("SCOREBUG pa: " + ex); } }
            try { PT0(); MusicPoll(); PT1("MusicPoll"); } catch (Exception ex) { if (!musErrOnce) { musErrOnce = true; Logger.LogError("SCOREBUG music: " + ex); } musState = 0; }
            try { PT0(); RefUpdate(); PT1("RefUpdate"); } catch (Exception ex) { if (!refErrOnce) { refErrOnce = true; Logger.LogError("SCOREBUG referee: " + ex); } }
            try { PT0(); UpdateExperts(); PT1("UpdateExperts"); } catch (Exception ex) { if (!xErrOnce) { xErrOnce = true; Logger.LogError("SCOREBUG experts: " + ex); } }
            if (mgr == null)
            {
                if (Time.realtimeSinceStartup < nextFind) return;
                nextFind = Time.realtimeSinceStartup + 2f;
                FindManager();
                if (mgr == null) return;
            }
            try { PT0(); Apply(); PT1("Apply"); PT0(); ApplyTestScore(); PT1("ApplyTestScore"); PT0(); ApplyQuarterCase(); PT1("ApplyQuarterCase"); PT0(); ApplyYardsShort(); PT1("ApplyYardsShort"); PT0(); UpdateTicker(); PT1("UpdateTicker"); if (dumpUiPending) { dumpUiPending = false; DumpUi(); } } catch (Exception ex) { if (errs++ < 5) Logger.LogError("SCOREBUG apply: " + ex); }
        }

        int errs;

        // ---- perf_log: measures how long each part of the mod takes per frame (perf_log 1 in scorebug.txt) ----
        static bool musClipLog; static bool perfOn; static float perfWindow = 10f, perfStart = -1f, perfWorst; static long perfT; static int perfFrames, perfGc0; static double perfFrameSum;
        static readonly Dictionary<string, double[]> perfTab = new Dictionary<string, double[]>();   // [0] total ms, [1] worst ms, [2] calls
        // ---- perf_log 2: also times Axis Mod Core (its Update/LateUpdate/FixedUpdate/OnGUI and every Harmony patch it put on the game), each shown as "AMC Type.Method" ----
        static bool perfAmc, perfDeep, amcPerfDone; static float amcAt = -1f; static readonly Dictionary<MethodBase, string> amcNames = new Dictionary<MethodBase, string>();
        static void AmcPre(ref long __state) { __state = System.Diagnostics.Stopwatch.GetTimestamp(); }
        static void AmcPost(long __state, MethodBase __originalMethod)
        {
            if (!perfOn) return; string n;
            if (!amcNames.TryGetValue(__originalMethod, out n)) { n = "AMC " + (__originalMethod.DeclaringType == null ? "" : __originalMethod.DeclaringType.Name) + "." + __originalMethod.Name; amcNames[__originalMethod] = n; }
            PerfAdd(n, __state);
        }
        void AmcPerfInstall()
        {
            amcPerfDone = true;
            try
            {
                Assembly amc = null; foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies()) { string an = a.GetName().Name; if (an != null && an.IndexOf("AxisModCore", StringComparison.OrdinalIgnoreCase) >= 0) { amc = a; break; } }
                if (amc == null) { PaLog("perf: the Axis Mod Core assembly was not found"); return; }
                HarmonyLib.Harmony hm = new HarmonyLib.Harmony("hazen.mymod.scorebug.amcperf");
                HarmonyLib.HarmonyMethod pre = new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("AmcPre", BindingFlags.NonPublic | BindingFlags.Static));
                HarmonyLib.HarmonyMethod post = new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("AmcPost", BindingFlags.NonPublic | BindingFlags.Static));
                HashSet<MethodBase> todo = new HashSet<MethodBase>(); int lifecycle = 0, patches = 0;
                Type[] types; try { types = amc.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; }
                foreach (Type t in types)
                {
                    if (t == null || !typeof(Component).IsAssignableFrom(t)) continue;
                    foreach (string mn in new string[] { "Update", "LateUpdate", "FixedUpdate", "OnGUI" })
                    { MethodInfo m = t.GetMethod(mn, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null); if (m != null && !m.IsAbstract && !m.ContainsGenericParameters && todo.Add(m)) lifecycle++; }
                }
                try
                {
                    MethodInfo gam = typeof(HarmonyLib.Harmony).GetMethod("GetAllPatchedMethods", BindingFlags.Public | BindingFlags.Static);
                    MethodInfo gpi = typeof(HarmonyLib.Harmony).GetMethod("GetPatchInfo", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(MethodBase) }, null);
                    if (gam != null && gpi != null)
                        foreach (object om in (System.Collections.IEnumerable)gam.Invoke(null, null))
                        {
                            object pi = gpi.Invoke(null, new object[] { om }); if (pi == null) continue;
                            foreach (string ln in new string[] { "Prefixes", "Postfixes", "Finalizers" })
                            {
                                PropertyInfo lp = pi.GetType().GetProperty(ln); System.Collections.IEnumerable en = lp == null ? null : lp.GetValue(pi, null) as System.Collections.IEnumerable; if (en == null) continue;
                                foreach (object pt in en) { MethodInfo pm = XGet(pt, "PatchMethod") as MethodInfo; if (pm != null && pm.DeclaringType != null && pm.DeclaringType.Assembly == amc && !pm.IsAbstract && !pm.ContainsGenericParameters && todo.Count < 400 && todo.Add(pm)) patches++; }
                            }
                        }
                }
                catch (Exception ex) { PaLog("perf: reading the Axis Mod Core patches failed: " + ex.Message); }
                int ok = 0; foreach (MethodBase m in todo) { try { hm.Patch(m, pre, post); ok++; } catch { } }
                if (perfDeep) { try { GameTimingInstall(); } catch (Exception ex) { PaLog("perf 3: game script timing failed: " + ex.Message); } }
                PaLog("perf: Axis Mod Core timing installed on " + ok + " methods (" + lifecycle + " Update-type, " + patches + " game patches) - they show as 'AMC ...' in the perf lines");
            }
            catch (Exception ex) { PaLog("perf: Axis Mod Core timing failed: " + ex.Message); }
        }
        // ---- perf_log 3: time every Update/LateUpdate/FixedUpdate in the game's own code ("GAME asm.Type.Method") and read Unity's engine markers ----
        static readonly Dictionary<MethodBase, string[]> gameNames = new Dictionary<MethodBase, string[]>();
        static void GamePost(long __state, MethodBase __originalMethod)
        {
            if (!perfOn) return; string[] n;
            if (!gameNames.TryGetValue(__originalMethod, out n))
            {
                Type dt = __originalMethod.DeclaringType; string an = dt == null ? "" : dt.Assembly.GetName().Name;
                n = new string[] { "GAME " + (an == "Assembly-CSharp" ? "" : an + ": ") + (dt == null ? "" : dt.Name) + "." + __originalMethod.Name, "ASM " + an };
                gameNames[__originalMethod] = n;
            }
            PerfAdd(n[0], __state); PerfAdd(n[1], __state);
        }
        static bool GameAsm(string an)
        {
            if (string.IsNullOrEmpty(an)) return false;
            if (an.StartsWith("UnityEngine.UI", StringComparison.OrdinalIgnoreCase) || an.StartsWith("Unity.TextMeshPro", StringComparison.OrdinalIgnoreCase) || an.StartsWith("Unity.InputSystem", StringComparison.OrdinalIgnoreCase) || an.StartsWith("Unity.RenderPipelines", StringComparison.OrdinalIgnoreCase)) return true;
            string[] skip = { "System", "mscorlib", "Mono.", "Unity", "BepInEx", "0Harmony", "MonoMod", "netstandard", "Newtonsoft", "Microsoft", "Accessibility", "nunit", "ICSharpCode", "I18N", "Cecil", "HarmonyXInterop", "AxisModCore", "Steamworks", "com.rlabrecque" };
            foreach (string k in skip) if (an.StartsWith(k, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
        void GameTimingInstall()
        {
            HarmonyLib.Harmony hm = new HarmonyLib.Harmony("hazen.mymod.scorebug.gameperf");
            HarmonyLib.HarmonyMethod pre = new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("AmcPre", BindingFlags.NonPublic | BindingFlags.Static));
            HarmonyLib.HarmonyMethod post = new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("GamePost", BindingFlags.NonPublic | BindingFlags.Static));
            int ok = 0, fail = 0; StringBuilder asms = new StringBuilder();
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string an = a.GetName().Name; if (!GameAsm(an)) continue; int before = ok;
                Type[] types; try { types = a.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; } catch { continue; }
                foreach (Type t in types)
                {
                    if (t == null || !typeof(Component).IsAssignableFrom(t) || t.ContainsGenericParameters) continue;
                    foreach (string mn in new string[] { "Update", "LateUpdate", "FixedUpdate" })
                    {
                        MethodInfo m = null; try { m = t.GetMethod(mn, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null); } catch { }
                        if (m == null || m.IsAbstract || m.ContainsGenericParameters) continue;
                        try { hm.Patch(m, pre, post); ok++; } catch { fail++; }
                    }
                }
                if (ok > before) asms.Append(an + " (" + (ok - before) + "), ");
            }
            PaLog("perf 3: game script timing installed on " + ok + " Update/LateUpdate/FixedUpdate methods (" + fail + " failed) in: " + asms);
        }
        static readonly List<string> engNames = new List<string>(); static readonly List<object> engRecs = new List<object>(); static readonly List<double> engSum = new List<double>(), engMax = new List<double>(); static int engN;
        static readonly string[] engWant = { "PlayerLoop", "Main Thread", "Render Thread", "Update.", "PreUpdate.", "FixedUpdate.", "PreLateUpdate.", "PostLateUpdate.", "Animat", "Physics", "Cull", "Shadow", "Canvas", "UGUI", "Camera", "Gfx", "WaitFor", "Skin", "Particle", "Audio", "Director", "Mono.JIT", "GC.", "Render", "Script", "Coroutine", "Cinemachine", "VFX", "NavMesh", "Ragdoll", "Cloth", "Light", "Batch", "Job" };
        void EngInit()
        {
            Type ht = FindTypeAny("Unity.Profiling.LowLevel.Unsafe.ProfilerRecorderHandle"), rt = FindTypeAny("Unity.Profiling.ProfilerRecorder"), ot = FindTypeAny("Unity.Profiling.ProfilerRecorderOptions");
            if (ht == null || rt == null) { Logger.LogInfo("SCOREBUG perf 3: this Unity can't list profiler markers"); return; }
            MethodInfo ga = ht.GetMethod("GetAvailable", BindingFlags.Public | BindingFlags.Static), gd = ht.GetMethod("GetDescription", BindingFlags.Public | BindingFlags.Static);
            object list = Activator.CreateInstance(typeof(List<>).MakeGenericType(ht)); ga.Invoke(null, new object[] { list });
            MethodInfo sn = null; foreach (MethodInfo m in rt.GetMethods(BindingFlags.Public | BindingFlags.Static)) if (m.Name == "StartNew" && m.GetParameters().Length == 4 && m.GetParameters()[1].ParameterType == typeof(string)) { sn = m; break; }
            object opts = null; try { opts = Enum.Parse(ot, "StartImmediately, SumAllSamplesInFrame, WrapAroundWhenCapacityReached"); } catch { }
            StringBuilder all = new StringBuilder("category | name | unit\n"); int total = 0, tm = 0; List<string[]> found = new List<string[]>();
            foreach (object h in (System.Collections.IEnumerable)list)
            {
                object d = gd.Invoke(null, new object[] { h }); object cat = UInst(d, "Category"); string name = UInst(d, "Name") as string, unit = GpuS(UInst(d, "UnitType")), cn = cat == null ? "?" : GpuS(UInst(cat, "Name"));
                if (name == null) continue; total++; all.Append(cn + " | " + name + " | " + unit + "\n");
                if (unit != "TimeNanoseconds") continue; tm++;
                bool want = false; foreach (string w in engWant) if (name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) { want = true; break; }
                if (want && engNames.Count < 140) { object r = null; try { r = sn.Invoke(null, new object[] { cat, name, 1, opts }); } catch { } if (r != null && (bool)UInst(r, "Valid")) { engNames.Add(name); engRecs.Add(r); engSum.Add(0); engMax.Add(0); } }
            }
            try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(cfgPath), "perf_markers.txt"), all.ToString()); } catch { }
            Logger.LogInfo("SCOREBUG perf 3: " + total + " profiler markers/counters exist in this build (" + tm + " are timers); recording " + engNames.Count + " of them. Full list written to perf_markers.txt");
        }
        static void EngSample()
        {
            if (engRecs.Count == 0) return; bool any = false;
            for (int i = 0; i < engRecs.Count; i++)
            {
                object v = UInst(engRecs[i], "LastValue"); if (!(v is long)) continue; double ms = (long)v / 1e6; if (ms <= 0) continue;
                engSum[i] += ms; if (ms > engMax[i]) engMax[i] = ms; any = true;
            }
            if (any) engN++;
        }
        static string EngReport()
        {
            if (engRecs.Count == 0 || engN == 0) return "";
            List<int> idx = new List<int>(); for (int i = 0; i < engRecs.Count; i++) if (engSum[i] > 0) idx.Add(i);
            idx.Sort(delegate (int x, int y) { return engSum[y].CompareTo(engSum[x]); });
            StringBuilder sb = new StringBuilder("\n    ENGINE markers (ms per frame, nested/inclusive so they overlap):"); int shown = 0;
            foreach (int i in idx) { if (shown++ >= 30) break; sb.Append("\n      " + engNames[i].PadRight(52) + " avg " + (engSum[i] / engN).ToString("0.00") + "   worst " + engMax[i].ToString("0.0")); }
            for (int i = 0; i < engRecs.Count; i++) { engSum[i] = 0; engMax[i] = 0; } engN = 0;
            return sb.ToString();
        }
        // ---- amc_throttle_ui N (N >= 2): Axis Mod Core's SliderArrows.Update and GlyphFix.Update (menu cosmetics that cost ~1.5 ms every frame, also during a match) only run every Nth frame while a match is running ----
        static int amcThrottle; static bool amcThrDone; static float amcThrAt = -1f;
        static bool AmcThrottle_Pre() { return amcThrottle < 2 || !refInMatch || (Time.frameCount % amcThrottle) == 0; }
        void AmcThrottleInstall()
        {
            amcThrDone = true;
            try
            {
                Assembly amc = null; foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies()) { string an = a.GetName().Name; if (an != null && an.IndexOf("AxisModCore", StringComparison.OrdinalIgnoreCase) >= 0) { amc = a; break; } }
                if (amc == null) { PaLog("amc_throttle_ui: the Axis Mod Core assembly was not found"); return; }
                HarmonyLib.Harmony hm = new HarmonyLib.Harmony("hazen.mymod.scorebug.amcthrottle");
                HarmonyLib.HarmonyMethod pre = new HarmonyLib.HarmonyMethod(typeof(ScoreBug).GetMethod("AmcThrottle_Pre", BindingFlags.NonPublic | BindingFlags.Static));
                Type[] types; try { types = amc.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; }
                int ok = 0; foreach (Type t in types)
                {
                    if (t == null || (t.Name != "SliderArrows" && t.Name != "GlyphFix")) continue;
                    MethodInfo m = t.GetMethod("Update", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                    if (m != null) { try { hm.Patch(m, pre); ok++; } catch (Exception ex) { PaLog("amc_throttle_ui: " + t.Name + " failed: " + ex.Message); } }
                }
                PaLog("amc_throttle_ui " + amcThrottle + ": " + ok + " Axis Mod Core menu updates now run every " + amcThrottle + "th frame during a match");
            }
            catch (Exception ex) { PaLog("amc_throttle_ui failed: " + ex.Message); }
        }
        static void PerfT(string n, Action a) { if (!perfOn) { a(); return; } long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); try { a(); } finally { PerfAdd(n, t0); } }
        static void PT0() { if (perfOn) perfT = System.Diagnostics.Stopwatch.GetTimestamp(); }
        static void PT1(string n) { if (perfOn) PerfAdd(n, perfT); }
        static void PerfAdd(string n, long t0)
        {
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; double[] a;
            if (!perfTab.TryGetValue(n, out a)) { a = new double[3]; perfTab[n] = a; }
            a[0] += ms; if (ms > a[1]) a[1] = ms; a[2]++;
        }
        void PerfFlush()
        {
            float now = Time.realtimeSinceStartup, dt = Time.unscaledDeltaTime;
            if (perfStart < 0f) { perfStart = now; perfGc0 = GC.CollectionCount(0); perfFrames = 0; perfFrameSum = 0; perfWorst = 0; perfTab.Clear(); return; }
            perfFrames++; perfFrameSum += dt; if (dt > perfWorst) perfWorst = dt;
            try { GpuSample(); } catch (Exception ex) { if (!gpuErr) { gpuErr = true; Logger.LogWarning("SCOREBUG gpu sample failed: " + ex.Message); } }
            if (now - perfStart < perfWindow) return;
            List<KeyValuePair<string, double[]>> rows = new List<KeyValuePair<string, double[]>>(perfTab);
            rows.Sort(delegate (KeyValuePair<string, double[]> x, KeyValuePair<string, double[]> y) { return y.Value[0].CompareTo(x.Value[0]); });
            StringBuilder sb = new StringBuilder(); int shown = 0;
            int shownG = 0;
            foreach (KeyValuePair<string, double[]> kv in rows)
            {
                bool g = perfDeep && (kv.Key.StartsWith("GAME ") || kv.Key.StartsWith("ASM "));
                if (g ? shownG++ >= 45 : shown++ >= (perfDeep ? 28 : perfAmc ? 18 : 9)) continue;
                sb.Append("\n    " + kv.Key.PadRight(g ? 56 : 32) + " avg " + (kv.Value[0] / Math.Max(1, perfFrames)).ToString("0.000") + " ms/frame   worst " + kv.Value[1].ToString("0.0") + " ms");
            }
            if (perfDeep) sb.Append(EngReport());
            double avgMs = (now - perfStart) / Math.Max(1, perfFrames) * 1000.0;      // real time per frame (the game's own delta time can be fixed at 1/60 s)
            Logger.LogInfo("SCOREBUG perf: " + (now - perfStart).ToString("0.0") + " s, " + perfFrames + " frames, game avg " + avgMs.ToString("0.0") + " ms/frame (" + (1000.0 / Math.Max(0.001, avgMs)).ToString("0") + " fps), worst frame " + (perfWorst * 1000f).ToString("0") + " ms, garbage collections " + (GC.CollectionCount(0) - perfGc0) + sb);
            try { GpuReport(avgMs); } catch (Exception ex) { Logger.LogWarning("SCOREBUG gpu report failed: " + ex.Message); }
            perfStart = now; perfGc0 = GC.CollectionCount(0); perfFrames = 0; perfFrameSum = 0; perfWorst = 0; perfTab.Clear();
        }
        // ---- GPU / render logging (perf_log 1 or 2): all through reflection so nothing here can stop the plugin loading ----
        static bool gpuInit, gpuOk, gpuErr, gpuInfoDone; static MethodInfo gpuCap, gpuGet; static Array gpuArr; static FieldInfo gpuFGpu, gpuFCpu, gpuFMain, gpuFRender, gpuFWait;
        static double gpuSum, gpuMax, gpuCpuSum, gpuMainSum, gpuRenSum, gpuWaitSum; static int gpuN, gpuCpuN, gpuOver;
        static object USt(string type, string member)
        {
            Type t = FindTypeAny(type); if (t == null) return null;
            try
            {
                PropertyInfo p = t.GetProperty(member, BindingFlags.Public | BindingFlags.Static); if (p != null) return p.GetValue(null, null);
                FieldInfo f = t.GetField(member, BindingFlags.Public | BindingFlags.Static); if (f != null) return f.GetValue(null);
            }
            catch { }
            return null;
        }
        static object UInst(object o, string member)
        {
            if (o == null) return null;
            try
            {
                Type t = o.GetType();
                PropertyInfo p = t.GetProperty(member, BindingFlags.Public | BindingFlags.Instance); if (p != null) return p.GetValue(o, null);
                FieldInfo f = t.GetField(member, BindingFlags.Public | BindingFlags.Instance); if (f != null) return f.GetValue(o);
            }
            catch { }
            return null;
        }
        // Profiler counters (work in a build even with Frame Timing Stats off): GPU frame time + draw calls / triangles etc.
        static readonly string[] recNames = { "GPU Frame Time", "Draw Calls Count", "Batches Count", "SetPass Calls Count", "Triangles Count", "Vertices Count", "Shadow Casters Count", "Render Textures Count" };
        static object[] recs; static double[] recSum, recMax; static int recN;
        void RecInit()
        {
            Type rt = FindTypeAny("Unity.Profiling.ProfilerRecorder"), ct = FindTypeAny("Unity.Profiling.ProfilerCategory");
            if (rt == null || ct == null) { Logger.LogInfo("SCOREBUG gpu: this Unity has no ProfilerRecorder"); return; }
            MethodInfo sn = null; foreach (MethodInfo m in rt.GetMethods(BindingFlags.Public | BindingFlags.Static)) if (m.Name == "StartNew" && m.GetParameters().Length >= 2 && m.GetParameters()[1].ParameterType == typeof(string)) { sn = m; break; }
            if (sn == null) { Logger.LogInfo("SCOREBUG gpu: ProfilerRecorder.StartNew not found"); return; }
            object[] cats = { USt("Unity.Profiling.ProfilerCategory", "Render"), USt("Unity.Profiling.ProfilerCategory", "Internal") };
            recs = new object[recNames.Length]; recSum = new double[recNames.Length]; recMax = new double[recNames.Length];
            StringBuilder ok = new StringBuilder(), bad = new StringBuilder(); int np = sn.GetParameters().Length;
            for (int i = 0; i < recNames.Length; i++)
            {
                foreach (object cat in cats)
                {
                    if (cat == null) continue;
                    try
                    {
                        object[] args = new object[np]; args[0] = cat; args[1] = recNames[i]; for (int k = 2; k < np; k++) args[k] = Type.Missing;
                        object r = sn.Invoke(null, BindingFlags.Default | BindingFlags.OptionalParamBinding, null, args, null);
                        if (r != null && (bool)UInst(r, "Valid")) { recs[i] = r; break; }
                    }
                    catch (Exception) { }
                }
                (recs[i] != null ? ok : bad).Append(recNames[i] + ", ");
            }
            Logger.LogInfo("SCOREBUG gpu: profiler counters found: " + (ok.Length > 0 ? ok.ToString() : "none") + " | missing: " + (bad.Length > 0 ? bad.ToString() : "none"));
        }
        static void RecSample()
        {
            if (recs == null) return; bool any = false;
            for (int i = 0; i < recs.Length; i++)
            {
                if (recs[i] == null) continue;
                object v = UInst(recs[i], "LastValue"); if (!(v is long)) continue;
                double d = (long)v; if (i == 0) d /= 1e6; if (d <= 0 && i == 0) continue;
                recSum[i] += d; if (d > recMax[i]) recMax[i] = d; any = true;
            }
            if (any) recN++;
        }
        // gfx_* keys: lower the render pipeline's shadow / quality settings. -1 (or removing the line) puts the game's own value back.
        static readonly Dictionary<string, float> gfxWant = new Dictionary<string, float>(), gfxOrig = new Dictionary<string, float>(), gfxLast = new Dictionary<string, float>();
        static float gfxNext; static bool gfxErr;
        void GfxApply()
        {
            object rp = USt("UnityEngine.Rendering.GraphicsSettings", "currentRenderPipeline"); if (rp == null) return;
            foreach (KeyValuePair<string, float> kv in new List<KeyValuePair<string, float>>(gfxWant))
            {
                PropertyInfo pi = rp.GetType().GetProperty(kv.Key, BindingFlags.Public | BindingFlags.Instance);
                if (pi == null || !pi.CanRead || !pi.CanWrite) { if (!gfxLast.ContainsKey(kv.Key)) { gfxLast[kv.Key] = -99f; Logger.LogInfo("SCOREBUG gfx: " + kv.Key + " can't be changed on this render pipeline"); } continue; }
                object cur = pi.GetValue(rp, null); float curF = cur is bool ? ((bool)cur ? 1f : 0f) : Convert.ToSingle(cur);
                if (!gfxOrig.ContainsKey(kv.Key)) { gfxOrig[kv.Key] = curF; Logger.LogInfo("SCOREBUG gfx: game's own " + kv.Key + " = " + curF.ToString("0.##")); }
                float want = kv.Value < 0 ? gfxOrig[kv.Key] : kv.Value;
                if (Math.Abs(curF - want) < 0.001f) continue;
                Type pt = pi.PropertyType; object nv = pt == typeof(bool) ? (object)(want > 0.5f) : (pt == typeof(int) ? (object)(int)Math.Round(want) : (pt == typeof(float) ? (object)want : (pt.IsEnum ? Enum.ToObject(pt, (int)Math.Round(want)) : null)));
                if (nv == null) continue;
                pi.SetValue(rp, nv, null); gfxLast[kv.Key] = want;
                Logger.LogInfo("SCOREBUG gfx: " + kv.Key + " " + curF.ToString("0.##") + " -> " + want.ToString("0.##"));
            }
        }
        static string GpuQual()
        {
            try { Type q = FindTypeAny("UnityEngine.QualitySettings"); int lv = (int)q.GetMethod("GetQualityLevel", BindingFlags.Public | BindingFlags.Static).Invoke(null, null); string[] nm = USt("UnityEngine.QualitySettings", "names") as string[]; return lv + (nm != null && lv < nm.Length ? " (" + nm[lv] + ")" : ""); } catch { return "?"; }
        }
        static string GpuS(object o) { return o == null ? "?" : (o is float ? ((float)o).ToString("0.##") : o.ToString()); }
        void GpuInitNow()
        {
            gpuInit = true;
            if (perfDeep) { try { EngInit(); } catch (Exception ex) { Logger.LogWarning("SCOREBUG perf 3 markers failed: " + ex.Message); } }
            try { RecInit(); } catch (Exception ex) { Logger.LogWarning("SCOREBUG gpu recorders failed: " + ex.Message); }
            Type mg = FindTypeAny("UnityEngine.FrameTimingManager"), ft = FindTypeAny("UnityEngine.FrameTiming");
            if (mg == null || ft == null) { Logger.LogInfo("SCOREBUG gpu: this Unity has no FrameTimingManager, so no GPU time can be read"); return; }
            bool en = true;
            try { MethodInfo ie = mg.GetMethod("IsFeatureEnabled", BindingFlags.Public | BindingFlags.Static); if (ie != null) en = (bool)ie.Invoke(null, null); } catch { }
            gpuCap = mg.GetMethod("CaptureFrameTimings", BindingFlags.Public | BindingFlags.Static);
            gpuGet = mg.GetMethod("GetLatestTimings", BindingFlags.Public | BindingFlags.Static);
            gpuFGpu = ft.GetField("gpuFrameTime"); gpuFCpu = ft.GetField("cpuFrameTime"); gpuFMain = ft.GetField("cpuMainThreadFrameTime");
            gpuFRender = ft.GetField("cpuRenderThreadFrameTime"); gpuFWait = ft.GetField("cpuMainThreadPresentWaitTime");
            gpuArr = Array.CreateInstance(ft, 1);
            gpuOk = en && gpuCap != null && gpuGet != null && gpuFGpu != null;
            Logger.LogInfo("SCOREBUG gpu: FrameTimingManager " + (en ? "enabled" : "DISABLED in this build (Frame Timing Stats is off, so GPU time will read 0)") + ", gpu recorder supported: " + GpuS(USt("UnityEngine.SystemInfo", "supportsGpuRecorder")));
        }
        void GpuInfoOnce()
        {
            gpuInfoDone = true;
            StringBuilder sb = new StringBuilder("SCOREBUG gpu info:");
            sb.Append("\n    gpu " + GpuS(USt("UnityEngine.SystemInfo", "graphicsDeviceName")) + " | api " + GpuS(USt("UnityEngine.SystemInfo", "graphicsDeviceType")) + " | vram " + GpuS(USt("UnityEngine.SystemInfo", "graphicsMemorySize")) + " MB | unified memory " + GpuS(USt("UnityEngine.SystemInfo", "hasUnifiedMemory")));
            sb.Append("\n    cpu " + GpuS(USt("UnityEngine.SystemInfo", "processorType")) + " x" + GpuS(USt("UnityEngine.SystemInfo", "processorCount")) + " | ram " + GpuS(USt("UnityEngine.SystemInfo", "systemMemorySize")) + " MB | multithreaded rendering " + GpuS(USt("UnityEngine.SystemInfo", "graphicsMultiThreaded")));
            object res = USt("UnityEngine.Screen", "currentResolution");
            sb.Append("\n    screen window " + GpuS(USt("UnityEngine.Screen", "width")) + "x" + GpuS(USt("UnityEngine.Screen", "height")) + " | fullscreen " + GpuS(USt("UnityEngine.Screen", "fullScreenMode")) + " | display " + GpuS(res) + " | dpi " + GpuS(USt("UnityEngine.Screen", "dpi")));
            sb.Append("\n    vSync " + GpuS(USt("UnityEngine.QualitySettings", "vSyncCount")) + " | target fps " + GpuS(USt("UnityEngine.Application", "targetFrameRate")) + " | quality level " + GpuQual() + " | msaa " + GpuS(USt("UnityEngine.QualitySettings", "antiAliasing")) + " | shadows " + GpuS(USt("UnityEngine.QualitySettings", "shadows")) + " | shadow dist " + GpuS(USt("UnityEngine.QualitySettings", "shadowDistance")) + " | pixel lights " + GpuS(USt("UnityEngine.QualitySettings", "pixelLightCount")) + " | aniso " + GpuS(USt("UnityEngine.QualitySettings", "anisotropicFiltering")));
            object rp = USt("UnityEngine.Rendering.GraphicsSettings", "currentRenderPipeline");
            if (rp != null) sb.Append("\n    render pipeline " + rp.GetType().Name + " | render scale " + GpuS(UInst(rp, "renderScale")) + " | urp msaa " + GpuS(UInst(rp, "msaaSampleCount")) + " | hdr " + GpuS(UInst(rp, "supportsHDR")) + " | main light shadows " + GpuS(UInst(rp, "supportsMainLightShadows")) + " res " + GpuS(UInst(rp, "mainLightShadowmapResolution")) + " | additional light shadows " + GpuS(UInst(rp, "supportsAdditionalLightShadows")) + " | additional lights/object " + GpuS(UInst(rp, "maxAdditionalLightsCount")) + " | soft shadows " + GpuS(UInst(rp, "supportsSoftShadows")) + " | shadow dist " + GpuS(UInst(rp, "shadowDistance")) + " | cascades " + GpuS(UInst(rp, "shadowCascadeCount")));
            Camera[] cams = Camera.allCameras;
            foreach (Camera c in cams)
            {
                if (c == null) continue;
                sb.Append("\n    camera '" + c.name + "' pixels " + c.pixelWidth + "x" + c.pixelHeight + " | fov " + c.fieldOfView.ToString("0.#") + " | far " + c.farClipPlane.ToString("0") + " | hdr " + c.allowHDR + " | msaa " + c.allowMSAA + " | dynamic res " + c.allowDynamicResolution + " | depth " + c.depth.ToString("0") + (c.targetTexture != null ? " | renders to texture " + c.targetTexture.width + "x" + c.targetTexture.height : ""));
            }
            Logger.LogInfo(sb.ToString());
        }
        void GpuSample()
        {
            if (!gpuInit) GpuInitNow();
            if (!gpuInfoDone && Time.realtimeSinceStartup > 5f) { try { GpuInfoOnce(); } catch (Exception ex) { gpuInfoDone = true; Logger.LogWarning("SCOREBUG gpu info failed: " + ex.Message); } }
            RecSample(); if (perfDeep) EngSample();
            if (!gpuOk) return;
            gpuCap.Invoke(null, null);
            object r = gpuGet.Invoke(null, new object[] { 1u, gpuArr });
            if (!(r is uint) || (uint)r < 1) return;
            object e = gpuArr.GetValue(0); double g = (double)gpuFGpu.GetValue(e);
            if (gpuFCpu != null) { double c = (double)gpuFCpu.GetValue(e); if (c > 0) { gpuCpuSum += c; gpuCpuN++; } }
            if (gpuFMain != null) gpuMainSum += (double)gpuFMain.GetValue(e);
            if (gpuFRender != null) gpuRenSum += (double)gpuFRender.GetValue(e);
            if (gpuFWait != null) gpuWaitSum += (double)gpuFWait.GetValue(e);
            if (g > 0) { gpuSum += g; gpuN++; if (g > gpuMax) gpuMax = g; if (g > 33.4) gpuOver++; }
        }
        void GpuReport(double frameMs)
        {
            StringBuilder sb = new StringBuilder("SCOREBUG gpu:");
            if (gpuOk && gpuN > 0)
            {
                double g = gpuSum / gpuN, c = gpuCpuN > 0 ? gpuCpuSum / gpuCpuN : 0, m = gpuCpuN > 0 ? gpuMainSum / gpuCpuN : 0, rt = gpuCpuN > 0 ? gpuRenSum / gpuCpuN : 0, w = gpuCpuN > 0 ? gpuWaitSum / gpuCpuN : 0;
                sb.Append(" GPU " + g.ToString("0.0") + " ms/frame (worst " + gpuMax.ToString("0.0") + ", " + gpuOver + " frames over 33 ms) | CPU frame " + c.ToString("0.0") + " ms (main thread " + m.ToString("0.0") + ", render thread " + rt.ToString("0.0") + ", waiting on present " + w.ToString("0.0") + ") | whole frame " + frameMs.ToString("0.0") + " ms");
                double busy = Math.Max(m - w, rt);
                string v = g >= frameMs * 0.85 ? "GPU-bound (the graphics card is the limit: lower resolution, shadows, render scale)" : (busy >= frameMs * 0.8 ? "CPU-bound (the processor is the limit, not the graphics)" : (w > frameMs * 0.3 ? "mostly waiting on vSync / present, so neither is maxed out" : "neither maxed out; possible spikes or sync stalls"));
                sb.Append("\n    verdict: " + v);
            }
            else if (recs != null && recs[0] != null && recN > 0 && recSum[0] > 0)
            {
                double g = recSum[0] / recN;
                sb.Append(" GPU " + g.ToString("0.0") + " ms/frame (worst " + recMax[0].ToString("0.0") + ") | whole frame " + frameMs.ToString("0.0") + " ms");
                sb.Append("\n    verdict: " + (g >= frameMs * 0.85 ? "GPU-bound (the graphics card is the limit: lower resolution, shadows, render scale)" : (g <= frameMs * 0.6 ? "NOT GPU-bound (the GPU is idle part of each frame; the processor is the limit)" : "mixed: GPU is busy about " + (g / frameMs * 100).ToString("0") + "% of the frame")));
            }
            else sb.Append(gpuOk ? " no GPU timing came back this window (the driver gives none yet)" : " GPU timing unavailable (Frame Timing Stats is off" + (recs != null && recs[0] == null ? ", and the profiler GPU counter is not offered by Metal here" : "") + ")");
            if (recs != null && recN > 0)
            {
                StringBuilder rs = new StringBuilder("\n    render load per frame:");
                for (int i = 1; i < recs.Length; i++) if (recs[i] != null) rs.Append(" " + recNames[i].Replace(" Count", "").ToLowerInvariant() + " " + (recSum[i] / recN).ToString("0") + " (max " + recMax[i].ToString("0") + "),");
                sb.Append(rs);
            }
            for (int i = 0; recs != null && i < recs.Length; i++) { recSum[i] = 0; recMax[i] = 0; } recN = 0;
            long gd = 0, tot = 0, res = 0, mono = 0;
            try
            {
                Type pf = FindTypeAny("UnityEngine.Profiling.Profiler");
                if (pf != null)
                {
                    MethodInfo m1 = pf.GetMethod("GetAllocatedMemoryForGraphicsDriver", BindingFlags.Public | BindingFlags.Static), m2 = pf.GetMethod("GetTotalAllocatedMemoryLong", BindingFlags.Public | BindingFlags.Static), m3 = pf.GetMethod("GetTotalReservedMemoryLong", BindingFlags.Public | BindingFlags.Static), m4 = pf.GetMethod("GetMonoUsedSizeLong", BindingFlags.Public | BindingFlags.Static);
                    if (m1 != null) gd = (long)m1.Invoke(null, null); if (m2 != null) tot = (long)m2.Invoke(null, null); if (m3 != null) res = (long)m3.Invoke(null, null); if (m4 != null) mono = (long)m4.Invoke(null, null);
                }
            }
            catch { }
            sb.Append("\n    memory: graphics driver " + (gd / 1048576) + " MB | unity allocated " + (tot / 1048576) + " MB of " + (res / 1048576) + " MB reserved | mono heap used " + (mono / 1048576) + " MB");
            Logger.LogInfo(sb.ToString());
            gpuSum = gpuMax = gpuCpuSum = gpuMainSum = gpuRenSum = gpuWaitSum = 0; gpuN = gpuCpuN = gpuOver = 0;
        }
        bool dumpUiPending, walkOnlyActive;
        readonly Dictionary<string, List<Transform>> uiByPath = new Dictionary<string, List<Transform>>();
        readonly Dictionary<string, List<Transform>> uiByName = new Dictionary<string, List<Transform>>();
        float nextUiIndex;

        readonly List<Transform> uiRoots = new List<Transform>();
        float nextUiRoots;

        // root canvas names used by 'ui:' lines, or null when a line has no path (then every canvas is indexed)
        bool uiNamesDone, uiAnyDone, uiAnyVal; HashSet<string> uiNamesVal;
        static float uiIdleSec = 15f, uiIndexSec = 3f, uiEmptyNext; static bool uiMissPrev; static float xScanGap = 1f;
        static readonly Dictionary<string, string> uiTrimCache = new Dictionary<string, string>();
        static bool IsUiKey(string k) { return k.Length > 2 && k[0] == 'u' && k[1] == 'i' && k[2] == ':'; }
        static string UiTrim(string key) { string r; if (!uiTrimCache.TryGetValue(key, out r)) { r = key.Substring(3).Trim(); uiTrimCache[key] = r; } return r; }
        HashSet<string> UiRootNames() { if (!uiNamesDone) { uiNamesVal = UiRootNamesCalc(); uiNamesDone = true; } return uiNamesVal; }
        bool AnyUiMods() { if (!uiAnyDone) { uiAnyVal = false; foreach (string mk in objMods.Keys) if (IsUiKey(mk)) { uiAnyVal = true; break; } uiAnyDone = true; } return uiAnyVal; }
        HashSet<string> UiRootNamesCalc()
        {
            HashSet<string> names = new HashSet<string>();
            foreach (string mk in objMods.Keys)
            {
                if (!mk.StartsWith("ui:")) continue;
                string k = mk.Substring(3).Trim();
                int i = k.IndexOf('/');
                if (i <= 0) return null;
                names.Add(k.Substring(0, i).Trim());
            }
            return names;
        }

        void BuildUiIndex()
        {
            uiByPath.Clear(); uiByName.Clear();
            Type ct = FindType("UnityEngine.Canvas");
            if (ct == null) return;
            PropertyInfo ir = ct.GetProperty("isRootCanvas");
            HashSet<string> names = UiRootNames();
            if (names == null)
            {
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(ct))
                {
                    Component c = o as Component;
                    if (c == null || !c.gameObject.scene.IsValid()) continue;
                    try { if (ir != null && !(bool)ir.GetValue(c, null)) continue; } catch { }
                    IndexUi(c.transform, "");
                }
                return;
            }
            if (uiRoots.Count == 0 || Time.realtimeSinceStartup >= nextUiRoots)
            {
                nextUiRoots = Time.realtimeSinceStartup + 2f;
                uiRoots.Clear();
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(ct))
                {
                    Component c = o as Component;
                    if (c == null || !c.gameObject.scene.IsValid()) continue;
                    try { if (ir != null && !(bool)ir.GetValue(c, null)) continue; } catch { }
                    if (names.Contains(c.gameObject.name.ToLowerInvariant())) uiRoots.Add(c.transform);
                }
            }
            foreach (Transform r in uiRoots) if (r != null) IndexUi(r, "");
        }

        void IndexUi(Transform t, string parentPath)
        {
            string path = parentPath.Length == 0 ? t.name : parentPath + "/" + t.name;
            Add(uiByName, t.name.ToLowerInvariant(), t);
            Add(uiByPath, path.ToLowerInvariant(), t);
            for (int i = 0; i < t.childCount; i++) IndexUi(t.GetChild(i), path);
        }

        // dump_ui: writes every active UI canvas (not just the score bar) to ui_hierarchy.txt
        void DumpUi()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("All active UI right now. Use names/paths with the prefix ui:  e.g.  pos ui:Canvas/Panel/Drive Stats 100 50");
            sb.AppendLine("format: name  components  | rect: anchoredPos size anchor min-max pivot | text/colour details");
            sb.AppendLine();
            Type ct = FindType("UnityEngine.Canvas");
            if (ct == null) return;
            PropertyInfo ir = ct.GetProperty("isRootCanvas");
            walkOnlyActive = true;
            try
            {
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(ct))
                {
                    Component c = o as Component;
                    if (c == null || !c.gameObject.scene.IsValid() || !c.gameObject.activeInHierarchy) continue;
                    try { if (ir != null && !(bool)ir.GetValue(c, null)) continue; } catch { }
                    sb.AppendLine("=== CANVAS " + c.gameObject.name + " ===");
                    Walk(c.transform, 0, sb);
                    sb.AppendLine();
                }
            }
            finally { walkOnlyActive = false; }
            string path = Path.Combine(Path.GetDirectoryName(hierPath), "ui_hierarchy.txt");
            File.WriteAllText(path, sb.ToString());
            Logger.LogInfo("SCOREBUG wrote " + path);
        }
        bool yardsShort;
        string dumpTypes = "";

        // cached: scanning every type of every assembly is slow, and some callers (kick meter hooks) run many times a second
        static readonly Dictionary<string, Type> typeAnyCache = new Dictionary<string, Type>(); static readonly Dictionary<string, float> typeAnyMiss = new Dictionary<string, float>();
        static Type FindTypeAny(string name)
        {
            Type c; if (typeAnyCache.TryGetValue(name, out c)) return c;
            float missAt; if (typeAnyMiss.TryGetValue(name, out missAt) && Time.realtimeSinceStartup - missAt < 10f) return null;    // a miss is only retried every 10 s
            Type t = FindType(name);
            if (t == null)
            {
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type[] all;
                    try { all = a.GetTypes(); } catch (ReflectionTypeLoadException e) { all = e.Types; } catch { continue; }
                    foreach (Type x in all) if (x != null && x.Name == name) { t = x; break; }
                    if (t != null) break;
                }
            }
            if (t != null) typeAnyCache[name] = t; else typeAnyMiss[name] = Time.realtimeSinceStartup;
            return t;
        }

        static string ValStr(object v)
        {
            if (v == null) return "null";
            UnityEngine.Object uo = v as UnityEngine.Object;
            if (uo != null) return uo.GetType().Name + "'" + uo.name + "'";
            if (v is string) return "\"" + v + "\"";
            if (v is System.Collections.IEnumerable)
            {
                int n = 0; StringBuilder b = new StringBuilder();
                foreach (object e in (System.Collections.IEnumerable)v) { if (n < 6) { if (n > 0) b.Append(", "); b.Append(ValStr(e)); } n++; }
                return "[" + n + ": " + b + (n > 6 ? ", ..." : "") + "]";
            }
            return v.GetType().IsPrimitive || v.GetType().IsEnum ? v.ToString() : v.GetType().Name;
        }

        // dump_type A,B,C: lists the fields / properties / methods of those game classes, plus the live values on each instance in the scene

        string dumpStatic = "";
        // dump_static Type.field,Type.field: prints the value of static fields (dictionaries, arrays, lists and the objects in them) to static_dump.txt
        static string DsShow(object v, int depth)
        {
            if (v == null) return "null";
            Type t = v.GetType();
            if (v is string) return "\"" + v + "\"";
            if (t.IsPrimitive || t.IsEnum || v is decimal) return v.ToString();
            if (depth > 4) return t.Name;
            StringBuilder sb = new StringBuilder();
            System.Collections.IDictionary d = v as System.Collections.IDictionary;
            if (d != null)
            {
                sb.Append("{" + d.Count + "}\n"); int n = 0;
                foreach (System.Collections.DictionaryEntry e in d) { if (n++ > 400) { sb.Append("  ...\n"); break; } sb.Append(new string(' ', depth * 2 + 2) + DsShow(e.Key, depth + 1) + " => " + DsShow(e.Value, depth + 1) + "\n"); }
                return sb.ToString().TrimEnd('\n');
            }
            System.Collections.IEnumerable en = v as System.Collections.IEnumerable;
            if (en != null)
            {
                sb.Append("[\n"); int n = 0;
                foreach (object o in en) { if (n++ > 400) { sb.Append("  ...\n"); break; } sb.Append(new string(' ', depth * 2 + 2) + DsShow(o, depth + 1) + "\n"); }
                sb.Append(new string(' ', depth * 2) + "]");
                return sb.ToString();
            }
            if ((t.Namespace ?? "").StartsWith("UnityEngine") || (t.Namespace ?? "").StartsWith("System") && !t.Name.StartsWith("ValueTuple") && !t.Name.StartsWith("Nullable")) return v.ToString();
            sb.Append("(");
            bool first = true;
            foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                object fv = null; try { fv = f.GetValue(v); } catch { }
                if (!first) sb.Append(", "); first = false;
                sb.Append(f.Name + "=" + DsShow(fv, depth + 1).Replace("\n", " "));
            }
            sb.Append(")");
            return sb.ToString();
        }

        void DumpStatics(string names)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string nm in names.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int dot = nm.LastIndexOf('.');
                if (dot <= 0) { sb.AppendLine("=== " + nm + " : need Type.field"); continue; }
                string tn = nm.Substring(0, dot), fn = nm.Substring(dot + 1);
                Type t = null;
                foreach (System.Reflection.Assembly a in AppDomain.CurrentDomain.GetAssemblies()) { try { t = a.GetType(tn); } catch { } if (t != null) break; }
                if (t == null) t = FindTypeAny(tn.Contains(".") ? tn.Substring(tn.LastIndexOf('.') + 1) : tn);
                if (t == null) { sb.AppendLine("=== " + nm + " : type NOT FOUND"); continue; }
                FieldInfo f = t.GetField(fn, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
                if (f == null) { sb.AppendLine("=== " + nm + " : field NOT FOUND"); continue; }
                object v = null; try { v = f.IsStatic ? f.GetValue(null) : null; } catch (Exception ex) { sb.AppendLine("=== " + nm + " : " + ex.Message); continue; }
                sb.AppendLine("=== " + nm + " (" + f.FieldType.Name + ") = " + DsShow(v, 0));
                sb.AppendLine();
            }
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(hierPath), "static_dump.txt");
            System.IO.File.WriteAllText(path, sb.ToString());
            Logger.LogInfo("SCOREBUG dump_static: wrote " + path);
        }

        string findTypes = "", findMembers = "", setClockArg = "";
        // find_types kw1,kw2: writes find_types.txt with every game class whose name contains one of the words
        void FindTypesNow(string kws)
        {
            StringBuilder sb = new StringBuilder();
            string[] ks = kws.ToLowerInvariant().Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (System.Reflection.Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string an = a.GetName().Name; if (!an.StartsWith("Assembly-CSharp") && !an.StartsWith("Game") && !an.StartsWith("Axis")) continue;
                Type[] ts; try { ts = a.GetTypes(); } catch (ReflectionTypeLoadException rx) { ts = rx.Types; } catch { continue; }
                foreach (Type t in ts) { if (t == null) continue; string n = t.Name.ToLowerInvariant(); foreach (string k in ks) if (n.Contains(k)) { sb.AppendLine(t.FullName + "   : " + (t.BaseType == null ? "" : t.BaseType.Name) + "   [" + an + "]"); break; } }
            }
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(hierPath), "find_types.txt");
            System.IO.File.WriteAllText(path, sb.ToString());
            Logger.LogInfo("SCOREBUG find_types: wrote " + path);
        }

        // set_clock Q M:SS  (test tool): puts the game clock at M:SS remaining in quarter Q, e.g.  set_clock 2 2:05  then the game's own two-minute warning logic takes over
        static object TmCall(Type tm, string name, params object[] args)
        {
            MethodInfo mi = tm.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (mi == null) throw new Exception("TimeManager." + name + " not found");
            return mi.Invoke(null, args);
        }

        void SetClockNow(string arg)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(arg, @"^\s*(\d)\s+(\d+):(\d\d)\s*$");
            if (!m.Success) { Logger.LogWarning("SCOREBUG set_clock: use  set_clock QUARTER M:SS   e.g.  set_clock 2 2:05"); return; }
            int q = int.Parse(m.Groups[1].Value), rem = int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value);
            Type tm = FindTypeAny("TimeManager"); if (tm == null) { Logger.LogWarning("SCOREBUG set_clock: TimeManager not found"); return; }
            TmCall(tm, "SetQuarter", q);
            TmCall(tm, "SetTwoMinuteWarningDone", false);
            TmCall(tm, "SetShowTwoMinuteWarningAfterPlay", false);
            // the clock value is time ELAPSED on the on-screen quarter length (MinutesPerQuarter is something else), so ask the game: elapsed 0 = a full quarter left
            TmCall(tm, "SetGameClockValue", 0f);
            int len = Convert.ToInt32(TmCall(tm, "GetTotalSecondsRemaining"));
            if (len <= 0) len = rem;
            if (rem > len) rem = len;
            TmCall(tm, "SetGameClockValue", (float)(len - rem));
            int got = Convert.ToInt32(TmCall(tm, "GetTotalSecondsRemaining")); string how = "elapsed, quarter length " + len + " s";
            TmCall(tm, "SetDisplayMinutes", rem / 60); TmCall(tm, "SetDisplaySeconds", rem % 60);
            // refresh the scoreboard's own quarter and clock text
            if (sbSc != null)
            {
                MethodInfo sq = sbSc.GetType().GetMethod("SetQuarter", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (sq != null) sq.Invoke(sbSc, null);
                MethodInfo sg = sbSc.GetType().GetMethod("SetGameClock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new Type[] { typeof(int), typeof(int) }, null);
                if (sg != null) sg.Invoke(sbSc, new object[] { rem / 60, rem % 60 });
            }
            Logger.LogInfo("SCOREBUG set_clock: quarter " + q + ", wanted " + rem + " s left; clock value is " + how + "; game now reports " + got + " s left, display " + TmCall(tm, "GetDisplayMinutes") + ":" + TmCall(tm, "GetDisplaySeconds") + ", quarter " + TmCall(tm, "GetQuarter"));
        }

        // find_members kw1,kw2: writes find_members.txt with every field / property / method (in the game and AxisModCore) whose NAME contains one of the words
        void FindMembersNow(string kws)
        {
            StringBuilder sb = new StringBuilder(); int count = 0;
            string[] ks = kws.ToLowerInvariant().Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (System.Reflection.Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string an = a.GetName().Name; if (!an.StartsWith("Assembly-CSharp") && !an.StartsWith("Axis")) continue;
                Type[] ts; try { ts = a.GetTypes(); } catch (ReflectionTypeLoadException rx) { ts = rx.Types; } catch { continue; }
                foreach (Type t in ts)
                {
                    if (t == null || count > 800) continue;
                    MemberInfo[] ms; try { ms = t.GetMembers(all); } catch { continue; }
                    foreach (MemberInfo m in ms)
                    {
                        if (m.MemberType == MemberTypes.NestedType || m.MemberType == MemberTypes.Constructor) continue;
                        string n = m.Name.ToLowerInvariant(); bool hit = false;
                        foreach (string k in ks) if (n.Contains(k)) { hit = true; break; }
                        if (!hit) continue;
                        sb.AppendLine("[" + an + "] " + t.FullName + "." + m.Name + "   (" + m.MemberType + ")");
                        count++;
                    }
                }
            }
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(hierPath), "find_members.txt");
            System.IO.File.WriteAllText(path, sb.ToString());
            Logger.LogInfo("SCOREBUG find_members: wrote " + path + " (" + count + " hits)");
        }

        void DumpTypes(string names)
        {
            StringBuilder sb = new StringBuilder();
            BindingFlags decl = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (string nm in names.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (nm.Contains("."))
                {
                    string[] parts = nm.Split('.');
                    Type t0 = FindTypeAny(parts[0]);
                    object cur = null;
                    if (t0 != null && typeof(UnityEngine.Object).IsAssignableFrom(t0))
                        foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(t0)) { Component cc = o as Component; if (cc != null && cc.gameObject.scene.IsValid()) { cur = o; break; } }
                    for (int pi = 1; pi < parts.Length && cur != null; pi++)
                    {
                        object nxt = null; bool got = false;
                        for (Type c = cur.GetType(); c != null && !got; c = c.BaseType)
                        {
                            FieldInfo f = c.GetField(parts[pi], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                            if (f != null) { try { nxt = f.GetValue(cur); } catch { } got = true; break; }
                            PropertyInfo pr = c.GetProperty(parts[pi], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                            if (pr != null && pr.GetIndexParameters().Length == 0) { try { nxt = pr.GetValue(cur, null); } catch { } got = true; break; }
                        }
                        cur = nxt;
                    }
                    sb.AppendLine("=== " + nm + " -> " + (cur == null ? "null (not found / not on screen)" : cur.GetType().FullName));
                    if (cur != null)
                    {
                        for (Type c = cur.GetType(); c != null && c != typeof(object) && !(c.Namespace ?? "").StartsWith("UnityEngine") && !(c.Namespace ?? "").StartsWith("System"); c = c.BaseType)
                        {
                            foreach (FieldInfo f in c.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)) { object v = null; try { v = f.GetValue(cur); } catch { } sb.AppendLine("  field " + f.FieldType.Name + " " + f.Name + " = " + ValStr(v)); }
                            foreach (PropertyInfo pr in c.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)) { if (pr.GetIndexParameters().Length > 0 || !pr.CanRead) continue; object v = null; try { v = pr.GetValue(cur, null); } catch { } sb.AppendLine("  prop  " + pr.PropertyType.Name + " " + pr.Name + " = " + ValStr(v)); }
                            foreach (MethodInfo m in c.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                            {
                                if (m.IsSpecialName) continue;
                                StringBuilder ps = new StringBuilder();
                                foreach (ParameterInfo pi2 in m.GetParameters()) { if (ps.Length > 0) ps.Append(", "); ps.Append(pi2.ParameterType.Name + " " + pi2.Name); }
                                sb.AppendLine("  method " + m.ReturnType.Name + " " + m.Name + "(" + ps + ")");
                            }
                        }
                    }
                    sb.AppendLine();
                    continue;
                }
                Type t = FindTypeAny(nm);
                if (t == null) { sb.AppendLine("=== " + nm + " : NOT FOUND"); sb.AppendLine(); continue; }
                sb.AppendLine("=== " + t.FullName + " : " + (t.BaseType == null ? "" : t.BaseType.FullName) + "   [" + t.Assembly.GetName().Name + "]");
                for (Type c = t; c != null && c != typeof(object) && !(c.Namespace ?? "").StartsWith("UnityEngine") && !(c.Namespace ?? "").StartsWith("System"); c = c.BaseType)
                {
                    if (c != t) sb.AppendLine("  -- inherited from " + c.FullName);
                    foreach (FieldInfo f in c.GetFields(decl)) sb.AppendLine("  field  " + f.FieldType.Name + " " + f.Name + (f.IsStatic ? "  [static]" : "") + (f.IsPublic ? "" : "  [private]"));
                    foreach (PropertyInfo p in c.GetProperties(decl)) sb.AppendLine("  prop   " + p.PropertyType.Name + " " + p.Name);
                    foreach (MethodInfo m in c.GetMethods(decl))
                    {
                        if (m.IsSpecialName) continue;
                        StringBuilder ps = new StringBuilder();
                        foreach (ParameterInfo pi in m.GetParameters()) { if (ps.Length > 0) ps.Append(", "); ps.Append(pi.ParameterType.Name + " " + pi.Name); }
                        sb.AppendLine("  method " + m.ReturnType.Name + " " + m.Name + "(" + ps + ")" + (m.IsStatic ? "  [static]" : ""));
                    }
                }
                if (typeof(UnityEngine.Object).IsAssignableFrom(t))
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(t))
                {
                    Component comp = o as Component;
                    if (comp == null || !comp.gameObject.scene.IsValid()) continue;
                    string path = comp.name; Transform up = comp.transform.parent;
                    while (up != null) { path = up.name + "/" + path; up = up.parent; }
                    sb.AppendLine("  instance " + path + (comp.gameObject.activeInHierarchy ? "" : "  [inactive]"));
                    for (Type c = t; c != null && !(c.Namespace ?? "").StartsWith("UnityEngine") && !(c.Namespace ?? "").StartsWith("System"); c = c.BaseType)
                        foreach (FieldInfo f in c.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                        { object v = null; try { v = f.GetValue(comp); } catch { } sb.AppendLine("     " + f.Name + " = " + ValStr(v)); }
                    Transform anc = comp.transform.parent; int depth = 0;
                    while (anc != null && depth++ < 8)
                    {
                        StringBuilder cs = new StringBuilder();
                        foreach (Component ac in anc.GetComponents<Component>()) if (ac != null) { string tn = ac.GetType().Name; if (tn != "RectTransform" && tn != "Transform" && tn != "CanvasRenderer") { if (cs.Length > 0) cs.Append(","); cs.Append(tn); } }
                        sb.AppendLine("     parent " + anc.name + "  " + cs);
                        anc = anc.parent;
                    }
                    break;   // first instance is enough
                }
                sb.AppendLine();
            }
            string outp = Path.Combine(Path.GetDirectoryName(hierPath), "type_dump.txt");
            File.WriteAllText(outp, sb.ToString());
            Logger.LogInfo("SCOREBUG wrote " + outp);
        }

        static Component TextCompOf(Transform t)
        {
            foreach (Component c in t.GetComponents<Component>())
            {
                if (c == null) continue;
                PropertyInfo p = c.GetType().GetProperty("text");
                if (p != null && p.PropertyType == typeof(string)) return c;
            }
            return null;
        }

        // "+25 YARDS" -> "+25", "-3 YARDS" -> "-3", "NO GAIN" -> "0"
        static string ShortYards(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            string u = s.ToUpperInvariant();
            if (u.Contains("NO GAIN")) return "0";
            int i = 0;
            while (i < u.Length && !char.IsDigit(u[i])) i++;
            if (i >= u.Length) return s;
            int j = i;
            while (j < u.Length && char.IsDigit(u[j])) j++;
            string n = u.Substring(i, j - i);
            if (n == "0") return "0";
            bool neg = u.Contains("-") || u.Contains("LOSS");
            return (neg ? "-" : "+") + n;
        }

        void ApplyYardsShort()
        {
            if (!yardsShort) return;
            if (byPath.Count == 0) BuildIndex();
            string[] keys = { "away team/yards gained popup/yardage value", "home team/yards gained popup/yardage value" };
            foreach (string k in keys)
            {
                List<Transform> l;
                if (!byPath.TryGetValue(k, out l)) continue;
                foreach (Transform t in l)
                {
                    if (t == null) continue;
                    Component c = TextCompOf(t);
                    if (c == null) continue;
                    string cur = TextOf(c);
                    string sh = ShortYards(cur);
                    if (sh != null && sh != cur) SetTextOf(c, sh);
                }
            }
        }
        bool quarterProper;

        // quarter_case proper: "1ST" -> "1st" (also turns off an all-caps font style on that text)
        void ApplyQuarterCase()
        {
            if (!quarterProper) return;
            Component q = GetC("quarter_Txt");
            if (q == null) return;
            try
            {
                PropertyInfo fs = q.GetType().GetProperty("fontStyle");
                if (fs != null && fs.PropertyType.IsEnum)
                {
                    int iv = Convert.ToInt32(fs.GetValue(q, null));
                    if ((iv & 16) != 0) fs.SetValue(q, Enum.ToObject(fs.PropertyType, iv & ~16), null);
                }
            }
            catch { }
            string t = TextOf(q);
            if (string.IsNullOrEmpty(t)) return;
            int i = 0;
            while (i < t.Length && char.IsDigit(t[i])) i++;
            if (i == 0 || i >= t.Length) return;
            string suf = t.Substring(i);
            if (suf == "ST" || suf == "ND" || suf == "RD" || suf == "TH") SetTextOf(q, t.Substring(0, i) + suf.ToLowerInvariant());
        }
        bool testOn; string testAway = "", testHome = "";
        string savedAway, savedHome; bool testActive;

        // test_score AWAY HOME: forces the two score texts to these values (for layout checks); removing the line restores the real scores
        void ApplyTestScore()
        {
            Component a = GetC("awayScore_Txt"), h = GetC("homeScore_Txt");
            if (testOn)
            {
                if (!testActive)
                {
                    savedAway = TextOf(a); savedHome = TextOf(h);
                    testActive = true;
                }
                SetTextOf(a, testAway); SetTextOf(h, testHome);
            }
            else if (testActive)
            {
                if (savedAway != null) SetTextOf(a, savedAway);
                if (savedHome != null) SetTextOf(h, savedHome);
                testActive = false;
            }
        }

        static string TextOf(Component c)
        {
            if (c == null) return null;
            PropertyInfo tp = c.GetType().GetProperty("text");
            return tp == null ? null : tp.GetValue(c, null) as string;
        }

        static void SetTextOf(Component c, string v)
        {
            if (c == null) return;
            PropertyInfo tp = c.GetType().GetProperty("text");
            if (tp != null && !string.Equals(tp.GetValue(c, null) as string, v)) tp.SetValue(c, v, null);
        }
        bool haveRoot;
        Vector3 basePos, baseScale, lastPos, lastScale;

        void Apply()
        {
            // whole bar: remember where the game puts it, and only add our change on top of that
            Component cg = GetC("mainWindow_CG");
            if (cg != null)
            {
                Transform root = cg.transform;
                if (!haveRoot)
                {
                    basePos = root.localPosition; baseScale = root.localScale;
                    lastPos = basePos; lastScale = baseScale; haveRoot = true;
                }
                else
                {
                    if (root.localPosition != lastPos) basePos = root.localPosition;     // the game moved it (e.g. top / bottom setting)
                    if (root.localScale != lastScale) baseScale = root.localScale;
                }
                if (enabledCfg && barPin && pinActive)
                {
                    root.localScale = baseScale * (scale * uiScale);      // position is pinned to the screen (BarPin), so a resolution change can not move the bar
                }
                else if (enabledCfg)
                {
                    root.localScale = baseScale * (scale * uiScale);
                    float lift = (tickerOn && barLift != 0f) ? (barLift + (TkH() - tkHeight)) * Mathf.Clamp01(-basePos.y / 200f) : 0f;
                    root.localPosition = basePos + new Vector3(offX, offY + lift, 0f);
                }
                else { root.localScale = baseScale; root.localPosition = basePos; }
                lastPos = root.localPosition; lastScale = root.localScale;
                if (enabledCfg && barPin) { try { BarPin(root); } catch (Exception ex) { if (pinErr++ < 3) Logger.LogWarning("SCOREBUG bar_pin: " + ex.Message); } }
            }
            if (!enabledCfg) return;

            // panels
            ApplyBg("homeBackground_Img", homeC);
            ApplyBg("awayBackground_Img", awayC);

            // text
            foreach (string f in nameF) ApplyText(f, textC, textScale);
            foreach (string f in scoreF) ApplyText(f, scoreC ?? textC, textScale * scoreScale);
            ApplyScoreOutline();
            foreach (string f in clockF) ApplyText(f, clockC ?? textC, textScale * clockScale);
            ApplyText("quarter_Txt", textC, textScale);
            ApplyText("yardline_Txt", textC, textScale);
            ApplyText("downAndDistance_Txt", ddC ?? textC, textScale);

            // hiding
            HideGroup("logos", logoF);
            HideGroup("timeouts", timeoutF);
            HideGroup("possession", possF);
            HideGroup("teamnames", nameF);
            HideGroup("scores", scoreF);
            HideGroup("clock", clockF);
            HideGroup("quarter", new[] { "quarter_Txt" });
            HideGroup("down", new[] { "downAndDistance_Txt" });
            HideGroup("yardline", new[] { "yardline_Txt" });
            HideTransform("fieldarrow", GetC("fieldPositionArrow_Trans") != null ? GetC("fieldPositionArrow_Trans").transform : (Get("fieldPositionArrow_Trans") as Transform));
            HideCanvasGroups("yardsgained", new[] { "homeYardsGained_CG", "awayYardsGained_CG" });

            { long pqO = perfOn ? System.Diagnostics.Stopwatch.GetTimestamp() : 0; ApplyObjMods(); if (perfOn) PerfAdd("Apply>ObjMods", pqO); }
            if (panelsDirty) BuildPanels();
            ApplyPlayClockBox();

            ApplyFont();
        }


        // ---- bar_pin: keeps the score bar at the same spot on the SCREEN, whatever the resolution (the game re-lays it out when the resolution changes mid-game)
        // The spot is captured once (3 s after the bar first appears at a steady resolution) as a fraction of the screen, then re-applied every frame. bar_pin_x / bar_pin_y (0 to 1, from the bottom left) override it.
        static bool barPin = true; static float barPinX = -1f, barPinY = -1f; Vector2 barFrac; bool barFracHave, pinOverlay, pinChecked; int pinW, pinH, pinErr; float pinStable = -1f;
        static Type screenT; static int ScreenDim(string n) { if (screenT == null) screenT = FindTypeAny("Screen"); PropertyInfo p = screenT == null ? null : screenT.GetProperty(n, BindingFlags.Public | BindingFlags.Static); return p == null ? 0 : Convert.ToInt32(p.GetValue(null, null)); }
        void BarPin(Transform root)
        {
            int W = ScreenDim("width"), H = ScreenDim("height"); if (W <= 0 || H <= 0) return; float now = Time.realtimeSinceStartup;
            if (W != pinW || H != pinH)
            {
                if (pinW != 0) Logger.LogInfo("SCOREBUG bar_pin: resolution changed " + pinW + "x" + pinH + " -> " + W + "x" + H + "; bar world position " + root.position + ", local " + root.localPosition);
                pinW = W; pinH = H; pinStable = now; pinChecked = false;
            }
            if (!pinChecked)
            {
                pinChecked = true; pinOverlay = false; pinCanvas = null; string info = "";
                try
                {
                    Type ct = FindTypeAny("Canvas"); Component cv = null;
                    MethodInfo gp = typeof(Component).GetMethod("GetComponentInParent", new[] { typeof(Type) }); if (ct != null && gp != null) cv = gp.Invoke(root, new object[] { ct }) as Component;
                    if (cv != null)
                    {
                        pinCanvas = cv; object rm = XGet(cv, "renderMode"); pinOverlay = rm != null && rm.ToString() == "ScreenSpaceOverlay";
                        info = "canvas '" + cv.name + "' renderMode=" + rm + " scaleFactor=" + XGet(cv, "scaleFactor") + " pixelRect=" + XGet(cv, "pixelRect");
                    }
                    else info = "no canvas found above the bar";
                }
                catch (Exception ex) { info = "canvas check failed: " + ex.Message; }
                Logger.LogInfo("SCOREBUG bar_pin: screen " + W + "x" + H + " | " + info);
            }
            // measure where the bottom edge of the "Away Team" panel is, in screen pixels from the bottom (the canvas rectangle gives the units-per-pixel, so this works for a world-space canvas too)
            Transform panel = null; List<Transform> pl; if (byName.TryGetValue("away team", out pl) && pl.Count > 0) panel = pl[0];
            if (panel == null) { if (pinWarn++ < 2) Logger.LogWarning("SCOREBUG bar_pin: no 'Away Team' panel to measure"); return; }
            float px = float.NaN, upp = 1f;
            try
            {
                if (pinCorners == null) pinCorners = new Vector3[4]; if (pinCornersC == null) pinCornersC = new Vector3[4];
                MethodInfo gwc = panel.GetType().GetMethod("GetWorldCorners", new[] { typeof(Vector3[]) }); if (gwc == null) return;
                gwc.Invoke(panel, new object[] { pinCorners }); float cb = 0f; upp = 1f;
                if (!pinOverlay && pinCanvas != null) { gwc.Invoke(pinCanvas.transform, new object[] { pinCornersC }); float cw = pinCornersC[2].x - pinCornersC[0].x; if (cw > 1e-4f) { upp = cw / W; cb = pinCornersC[0].y; } }
                px = (pinCorners[0].y - cb) / upp;
            }
            catch { }
            if (float.IsNaN(px)) { if (pinWarn++ < 2) Logger.LogWarning("SCOREBUG bar_pin: could not measure the bar"); return; }
            // full screen starts with a world-space canvas where the bar can stay invisible until the window is toggled: once the spot is known, switch to the screen-overlay canvas the window mode uses
            if (!pinOverlay && barForceOverlay && pinCanvas != null && now - pinStable > 1.5f && forceTries < 4 && now - forceLast > 5f && !float.IsNaN(px))
            {
                if (float.IsNaN(barBaselinePx) && barBottomPx < 0f) { barBaselinePx = px; Logger.LogInfo("SCOREBUG bar_pin: starting bar spot remembered: bottom edge " + px.ToString("0.0") + " px"); }
                try
                {
                    PropertyInfo rmp = pinCanvas.GetType().GetProperty("renderMode"); object ov = Enum.Parse(rmp.PropertyType, "ScreenSpaceOverlay"); rmp.SetValue(pinCanvas, ov, null);
                    forceTries++; forceLast = now; pinOverlay = true; Logger.LogInfo("SCOREBUG bar_pin: switched the score bar's canvas to screen-overlay (try " + forceTries + ")");
                    return;
                }
                catch (Exception ex) { forceTries = 99; Logger.LogWarning("SCOREBUG bar_pin: could not switch the canvas: " + ex.Message); }
            }
            // the spot you start the game with (world-space canvas, nothing overridden) is remembered, and held after a resolution change flips the canvas
            if (!pinOverlay && barBottomPx < 0f && float.IsNaN(barBaselinePx) && now - pinStable > 3f) { barBaselinePx = px; Logger.LogInfo("SCOREBUG bar_pin: starting bar spot remembered: bottom edge " + px.ToString("0.0") + " px above the bottom of the screen (put bar_bottom_px " + px.ToString("0") + " in scorebug.txt to fix it)"); }
            float want = barBottomPx >= 0f ? barBottomPx : (float.IsNaN(barBaselinePx) ? 66.5f : barBaselinePx);
            pinActive = pinOverlay || barBottomPx >= 0f;
            if (!pinActive) return;
            float delta = want - px;
            if (Math.Abs(delta) > 0.5f)
            {
                root.position = new Vector3(pinOverlay ? W * 0.5f : root.position.x, root.position.y + delta * upp, root.position.z); lastPos = root.localPosition; basePos = lastPos;
                if (pinMoves++ < 8) Logger.LogInfo("SCOREBUG bar_pin: bar bottom was " + px.ToString("0.0") + " px, moved to " + want.ToString("0.0") + " px (screen " + W + "x" + H + ", " + (pinOverlay ? "overlay" : "world-space") + " canvas)");
            }
        }
        static bool barForceOverlay = true; int forceTries; float forceLast = -99f; static float barBottomPx = -1f; float barBaselinePx = float.NaN; bool pinActive; Component pinCanvas; Vector3[] pinCorners, pinCornersC; int pinWarn, pinMoves;

        void ApplyBg(string field, Color? c)
        {
            Component g = GetC(field);
            if (g == null) return;
            Color cur = GetColor(g);
            Color n = cur;
            if (c.HasValue) { n = new Color(c.Value.r, c.Value.g, c.Value.b, c.Value.a >= 0f ? c.Value.a : (panelAlpha >= 0f ? panelAlpha : cur.a)); }
            else if (panelAlpha >= 0f) n.a = panelAlpha;
            else return;
            if (Differs(n, cur)) SetColor(g, n);
        }

        void ApplyText(string field, Color? col, float sizeMul)
        {
            Component t = GetC(field);
            if (t == null) return;
            if (col.HasValue)
            {
                Color cur = GetColor(t);
                Color n = new Color(col.Value.r, col.Value.g, col.Value.b, col.Value.a >= 0f ? col.Value.a : cur.a);
                if (Differs(n, cur)) SetColor(t, n);
            }
            int id = Key(t);
            PropertyInfo fs = t.GetType().GetProperty("fontSize");
            if (fs != null)
            {
                float o;
                if (!origFont.TryGetValue(id, out o)) { o = (float)fs.GetValue(t, null); origFont[id] = o; }
                float want = o * sizeMul;
                float cur = (float)fs.GetValue(t, null);
                if (Math.Abs(cur - want) > 0.01f) fs.SetValue(t, want, null);
            }
        }

        void HideGroup(string name, string[] fieldNames)
        {
            bool h = hide.Contains(name);
            foreach (string fn in fieldNames)
            {
                object o = Get(fn);
                Array arr = o as Array;
                if (arr != null) { foreach (object e in arr) HideOne(e as Behaviour, h); }
                else HideOne(o as Behaviour, h);
            }
        }

        void HideOne(Behaviour b, bool h)
        {
            if (b == null) return;
            int id = Key(b);
            if (h) { if (b.enabled) b.enabled = false; forcedOff.Add(id); }
            else if (forcedOff.Remove(id)) b.enabled = true;
        }

        void HideCanvasGroups(string name, string[] fieldNames)
        {
            bool h = hide.Contains(name);
            foreach (string fn in fieldNames)
            {
                Component c = GetC(fn);
                if (c == null) continue;
                PropertyInfo a = c.GetType().GetProperty("alpha");
                if (a == null) continue;
                int id = Key(c);
                if (h) { if ((float)a.GetValue(c, null) > 0f) a.SetValue(c, 0f, null); forcedOff.Add(id); }
                else forcedOff.Remove(id);
            }
        }

        void HideTransform(string name, Transform t)
        {
            if (t == null) return;
            bool h = hide.Contains(name);
            int id = Key(t);
            if (!origScale.ContainsKey(id)) origScale[id] = t.localScale;
            if (h) { if (t.localScale != Vector3.zero) t.localScale = Vector3.zero; forcedOff.Add(id); }
            else if (forcedOff.Remove(id)) t.localScale = origScale[id];
        }

        // ---- per-piece controls: move / scale_obj / color_obj / hide_object, matched by name or by path from the bar root
        void BuildIndex()
        {
            byName.Clear(); byPath.Clear();
            Component cg = GetC("mainWindow_CG");
            if (cg == null) return;
            for (int i = 0; i < cg.transform.childCount; i++) IndexT(cg.transform.GetChild(i), "");
        }

        void IndexT(Transform t, string parentPath)
        {
            string path = parentPath.Length == 0 ? t.name : parentPath + "/" + t.name;
            Add(byName, t.name.ToLowerInvariant(), t);
            Add(byPath, path.ToLowerInvariant(), t);
            for (int i = 0; i < t.childCount; i++) IndexT(t.GetChild(i), path);
        }

        static void Add(Dictionary<string, List<Transform>> d, string k, Transform t)
        {
            List<Transform> l;
            if (!d.TryGetValue(k, out l)) { l = new List<Transform>(); d[k] = l; }
            l.Add(t);
        }

        List<Transform> Resolve(string key)
        {
            List<Transform> l;
            if (IsUiKey(key))
            {
                string k = UiTrim(key);
                if (uiByPath.Count == 0 && Time.realtimeSinceStartup >= uiEmptyNext) { uiEmptyNext = Time.realtimeSinceStartup + 1f; BuildUiIndex(); }
                if (k.Contains("/")) return uiByPath.TryGetValue(k, out l) ? l : null;
                return uiByName.TryGetValue(k, out l) ? l : null;
            }
            if (key.Length > 0 && key[0] == '/') key = key.Substring(1);
            else if (!key.Contains("/")) { return byName.TryGetValue(key, out l) ? l : null; }
            return byPath.TryGetValue(key, out l) ? l : null;
        }

        void ApplyObjMods(bool uiOnly = false)
        {
            if (byPath.Count == 0) BuildIndex();
            bool anyUi = AnyUiMods(); float nowU = Time.realtimeSinceStartup; bool uiMissNow = false;
            if (!uiOnly && anyUi && nowU >= nextUiIndex)
            {
                long pqU = perfOn ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                nextUiIndex = nowU + (UiRootNames() != null ? 0.15f : (uiMissPrev ? uiIndexSec : uiIdleSec));
                long swU = System.Diagnostics.Stopwatch.GetTimestamp(); BuildUiIndex(); double msU = (System.Diagnostics.Stopwatch.GetTimestamp() - swU) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (msU > 8.0) nextUiIndex = Math.Max(nextUiIndex, Time.realtimeSinceStartup + (float)(msU * 0.012));     // an expensive rebuild (tens of ms) waits ~12x as long, so it can cost at most ~8% of the time
                if (perfOn) PerfAdd("ObjMods>BuildUiIndex", pqU);
            }
            HashSet<int> touched = touchedBuf; touched.Clear();
            foreach (KeyValuePair<string, ObjMod> kv in objMods)
            {
                bool isUiK = IsUiKey(kv.Key);
                if (uiOnly && !isUiK) continue;
                List<Transform> list = Resolve(kv.Key);
                if (list == null) { if (isUiK) uiMissNow = true; if (warned.Add(kv.Key)) Logger.LogWarning("SCOREBUG no piece named '" + kv.Key + "' (see hierarchy.txt)"); continue; }
                ObjMod m = kv.Value;
                foreach (Transform t in list)
                {
                    if (t == null) { if (isUiK) uiMissNow = true; continue; }
                    int id = Key(t);
                    ObjState st;
                    if (!objStates.TryGetValue(id, out st)) { st = new ObjState(); st.t = t; objStates[id] = st; }
                    if (!st.have) { st.basePos = t.localPosition; st.baseScale = t.localScale; st.lastPos = st.basePos; st.lastScale = st.baseScale; st.have = true; }
                    else
                    {
                        if (st.active)
                        {
                            if (!m.hasPos && t.localPosition != st.lastPos) st.basePos = t.localPosition;
                            if (t.localScale != st.lastScale && !m.hide) st.baseScale = t.localScale;
                        }
                    }
                    touched.Add(id);
                    st.active = true;
                    if (m.hasPos)
                    {
                        Vector2 ap = GetV2(t, "anchoredPosition");
                        if (Math.Abs(ap.x - m.px) > 0.01f || Math.Abs(ap.y - m.py) > 0.01f) SetV2(t, "anchoredPosition", new Vector2(m.px, m.py));
                    }
                    else t.localPosition = st.basePos + new Vector3(m.dx, m.dy, 0f);
                    t.localScale = m.hide ? Vector3.zero : (m.scaleSet >= 0f ? new Vector3(m.scaleSet, m.scaleSet, 1f) : st.baseScale * m.sc);
                    st.lastPos = t.localPosition; st.lastScale = t.localScale;
                    if (m.width >= 0f)
                    {
                        Vector2 sz = GetV2(t, "sizeDelta");
                        if (!st.sizeSet) { st.origSize = sz; st.sizeSet = true; }
                        if (Math.Abs(sz.x - m.width) > 0.01f) SetV2(t, "sizeDelta", new Vector2(m.width, sz.y));
                    }
                    if (m.fontName != null)
                    {
                        if (st.fontComp == null || st.fontProp == null)
                        {
                            st.fontComp = null; st.fontProp = null;
                            foreach (Component fc in t.GetComponents<Component>())
                            {
                                if (fc == null) continue;
                                PropertyInfo fp = fc.GetType().GetProperty("font");
                                if (fp == null || fp.PropertyType.Name != "TMP_FontAsset") continue;
                                st.fontComp = fc; st.fontProp = fp; break;
                            }
                        }
                        if (st.fontComp != null && st.fontProp != null)
                        {
                            object want = FindFont(m.fontName);
                            if (want != null && !object.ReferenceEquals(st.fontProp.GetValue(st.fontComp, null), want)) st.fontProp.SetValue(st.fontComp, want, null);
                        }
                    }
                    if (m.hasSize)
                    {
                        Vector2 sz2 = GetV2(t, "sizeDelta");
                        if (!st.sizeSet) { st.origSize = sz2; st.sizeSet = true; }
                        if (Math.Abs(sz2.x - m.sw) > 0.01f || Math.Abs(sz2.y - m.sh) > 0.01f) SetV2(t, "sizeDelta", new Vector2(m.sw, m.sh));
                    }
                    if (m.noSprite)
                    {
                        if (st.colorComp == null) st.colorComp = FindColorComp(t);
                        if (st.spriteProp == null && st.colorComp != null) st.spriteProp = st.colorComp.GetType().GetProperty("sprite"); PropertyInfo sp = st.colorComp == null ? null : st.spriteProp;
                        if (sp != null)
                        {
                            if (!st.spriteSet) { st.origSprite = sp.GetValue(st.colorComp, null); st.spriteSet = true; }
                            if (sp.GetValue(st.colorComp, null) != null) sp.SetValue(st.colorComp, null, null);
                        }
                    }
                    if (m.col.HasValue)
                    {
                        if (st.colorComp == null) st.colorComp = FindColorComp(t);
                        if (st.colorComp != null)
                        {
                            if (!st.colorSet) { st.origColor = GetColor(st.colorComp); st.colorSet = true; }
                            Color cur = GetColor(st.colorComp);
                            Color n = new Color(m.col.Value.r, m.col.Value.g, m.col.Value.b, m.col.Value.a >= 0f ? m.col.Value.a : st.origColor.a);
                            if (Differs(n, cur)) SetColor(st.colorComp, n);
                        }
                    }
                }
            }
            if (!uiOnly) { if (uiMissNow && !uiMissPrev) { float fastAt = nowU + 0.3f; if (nextUiIndex > fastAt) nextUiIndex = fastAt; } uiMissPrev = uiMissNow; }
            if (uiOnly) return;
            // anything that was changed before but is no longer listed goes back to how the game had it
            foreach (KeyValuePair<int, ObjState> kv in objStates)
            {
                ObjState st = kv.Value;
                if (!st.active || touched.Contains(kv.Key) || st.t == null) continue;
                st.t.localPosition = st.basePos; st.t.localScale = st.baseScale;
                if (st.colorSet && st.colorComp != null) SetColor(st.colorComp, st.origColor);
                if (st.spriteSet && st.colorComp != null) { PropertyInfo sp = st.colorComp.GetType().GetProperty("sprite"); if (sp != null) sp.SetValue(st.colorComp, st.origSprite, null); }
                if (st.sizeSet) SetV2(st.t, "sizeDelta", st.origSize);
                st.active = false; st.colorSet = false; st.spriteSet = false; st.sizeSet = false;
            }
        }

        readonly HashSet<string> warned = new HashSet<string>();

        static Component FindColorComp(Transform t)
        {
            foreach (Component c in t.GetComponents<Component>())
            {
                if (c == null) continue;
                PropertyInfo p = c.GetType().GetProperty("color");
                if (p != null && p.PropertyType == typeof(Color)) return c;
            }
            return null;
        }

        // ---- extra panels (dark box behind the centre text) and the play-clock box

        // ---------------------------------------------------------------- bottom ticker (v0.6.0)
        // Content comes from Mods/ScoreBug/ticker.txt ("seg LABEL|#color" then "item TEXT" lines), written by build_ticker.py.
        bool tickerOn, tkAlways, tkDirty = true, tkPaged = true, tkTwo; float tkHeight2 = 64f;
        Component tkBoxA, tkBoxB, tkBoxS, tkBoxR, tkMarkImg, tkStripImg, tkTabImg; GameObject tkMarkGo, tkTabGo;
        float tkFont1 = -1f, tkBoxSize = -1f; string tkSep2 = "|"; Color tkBox = new Color(0.085f, 0.115f, 0.16f, 1f);
        bool Two { get { return tkPaged && tkTwo; } }
        // ticker_fit (default on): one-row label box, body text the same size as the label text, and the bar only as tall as that text needs (the score bug follows via bar_lift)
        bool tkFit = true, tkOneLine = true; float tkFitK = 1.6f;
        bool FitOne { get { return Two && tkFit && tkOneLine; } }
        float TkH() { return Two ? (FitOne ? Mathf.Round(BoxFont() * tkFitK) : tkHeight2) : tkHeight; }
        float LabelW() { return Two ? Mathf.Max(tkLabelW, 250f) : tkLabelW; }
        float BoxFont() { return tkBoxSize > 0f ? tkBoxSize : tkHeight2 * 0.42f; }
        float tkHold = 5f, tkEdge = 1.5f, pgT, pgVW = 1700f; int pgIdx, pgPhase; readonly List<GameObject> pgObjs = new List<GameObject>(); readonly List<float> pgW = new List<float>();
        float barLift, tkHeight = 34f, tkBottom, tkSpeed = 100f, tkFont = 22f, tkLabelW = 190f, tkGap = 110f, tkMargin;
        string tkFontName = "Redzone-BoldSemiCond SDF", tkSep = "\u2022";
        Color tkBg = new Color(0.04f, 0.06f, 0.09f, 0.96f), tkText = new Color(1f, 1f, 1f, 1f), tkAccent = new Color(1f, 0.82f, 0.12f, 1f);
        class Seg { public string name = ""; public List<string> r1 = new List<string>(), r2 = new List<string>(); public string b1 = "", b2 = "", br = ""; public int hl; public Color col; public List<string> items = new List<string>(); public float start, width; }
        readonly List<Seg> segs = new List<Seg>();
        DateTime tkFileTime = DateTime.MinValue; float nextTkCheck, tkX, tkTotal; int tkLabelIdx = -1, tkTries;
        GameObject tkRoot; Component tkLabelTxt, tkLabelImg; Transform tkScroller;

        void LoadTicker()
        {
            segs.Clear();
            string path = Path.Combine(dir, "ticker.txt");
            string[] lines;
            try { lines = File.ReadAllLines(path); } catch { tkDirty = true; return; }
            Seg cur = null;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line.StartsWith("seg ")) {
                    cur = new Seg(); string v = line.Substring(4).Trim(); int bar = v.LastIndexOf('|');
                    cur.col = tkAccent;
                    if (bar >= 0) { Color? c = ParseColor(v.Substring(bar + 1).Trim()); if (c.HasValue) cur.col = new Color(c.Value.r, c.Value.g, c.Value.b, 1f); v = v.Substring(0, bar); }
                    cur.name = v.Trim(); segs.Add(cur);
                }
                else if (line.StartsWith("item ") && cur != null) cur.items.Add(line.Substring(5).Trim());
                else if (line.StartsWith("row1 ") && cur != null) cur.r1.Add(line.Substring(5).Trim());
                else if (line.StartsWith("row2 ") && cur != null) cur.r2.Add(line.Substring(5).Trim());
                else if (line.StartsWith("box1 ") && cur != null) cur.b1 = line.Substring(5).Trim();
                else if (line.StartsWith("box2 ") && cur != null) cur.b2 = line.Substring(5).Trim();
                else if (line.StartsWith("boxr ") && cur != null) cur.br = line.Substring(5).Trim();
                else if (line.StartsWith("hl ") && cur != null) { int hv; cur.hl = int.TryParse(line.Substring(3).Trim(), out hv) ? hv : 0; }
            }
            segs.RemoveAll(x => x.items.Count == 0 && x.r1.Count == 0 && x.r2.Count == 0);
            tkTwo = false; foreach (Seg sg0 in segs) if (sg0.r1.Count > 0 || sg0.r2.Count > 0) tkTwo = true;
            tkOneLine = true; foreach (Seg sg2 in segs) if (sg2.r2.Count > 0) tkOneLine = false;
            tkDirty = true; tkTries = 0;
            Logger.LogInfo("SCOREBUG ticker loaded: " + segs.Count + " segment(s)");
        }

        static GameObject MakeRect(Transform parent, string name)
        {
            Type rt = FindType("UnityEngine.RectTransform");
            GameObject go = (GameObject)Activator.CreateInstance(typeof(GameObject), new object[] { name, new Type[] { rt } });
            go.transform.SetParent(parent, false);
            return go;
        }

        static void Rect(Transform t, float amx, float amy, float axx, float axy, float px, float py, Vector2 size, Vector2 pos)
        {
            SetV2(t, "anchorMin", new Vector2(amx, amy)); SetV2(t, "anchorMax", new Vector2(axx, axy)); SetV2(t, "pivot", new Vector2(px, py));
            SetV2(t, "sizeDelta", size); SetV2(t, "anchoredPosition", pos);
        }

        Component MakeTmp(Transform parent, string name, string text, float size, Color col, string align, bool bold)
        {
            Type tt = FindType("TMPro.TextMeshProUGUI");
            if (tt == null) return null;
            GameObject go = MakeRect(parent, name);
            Component c = go.AddComponent(tt);
            Type t = c.GetType();
            PropertyInfo p;
            object font = FindFont(tkFontName);
            p = t.GetProperty("font"); if (p != null && font != null) p.SetValue(c, font, null);
            p = t.GetProperty("fontSize"); if (p != null) p.SetValue(c, size, null);
            p = t.GetProperty("richText"); if (p != null) p.SetValue(c, true, null);
            p = t.GetProperty("raycastTarget"); if (p != null) p.SetValue(c, false, null);
            p = t.GetProperty("enableAutoSizing"); if (p != null) p.SetValue(c, false, null);
            p = t.GetProperty("alignment"); if (p != null && p.PropertyType.IsEnum) { try { p.SetValue(c, Enum.Parse(p.PropertyType, align), null); } catch { } }
            if (bold) { p = t.GetProperty("fontStyle"); if (p != null && p.PropertyType.IsEnum) { try { p.SetValue(c, Enum.Parse(p.PropertyType, "Bold"), null); } catch { } } }
            p = t.GetProperty("overflowMode"); if (p != null && p.PropertyType.IsEnum) { try { p.SetValue(c, Enum.Parse(p.PropertyType, "Overflow"), null); } catch { } }
            NoWrap(c);
            SetColor(c, col);
            SetTextOf(c, text);
            return c;
        }

        static string HexRgb(Color c) { return "#" + ((int)(c.r * 255f + 0.5f)).ToString("X2") + ((int)(c.g * 255f + 0.5f)).ToString("X2") + ((int)(c.b * 255f + 0.5f)).ToString("X2"); }

        static float PrefWidth(Component c)
        {
            PropertyInfo p = c.GetType().GetProperty("preferredWidth");
            return p == null ? 0f : (float)p.GetValue(c, null);
        }

        void BuildTicker(Transform parent)
        {
            if (tkRoot != null) UnityEngine.Object.Destroy(tkRoot);
            tkRoot = null; tkLabelTxt = null; tkLabelImg = null; tkScroller = null; tkLabelIdx = -1; tkBoxA = tkBoxB = tkBoxS = tkBoxR = tkMarkImg = tkStripImg = tkTabImg = null; tkMarkGo = null; tkTabGo = null;
            tkRoot = MakeRect(parent, "SB_Ticker");
            Rect(tkRoot.transform, 0f, 0f, 1f, 0f, 0.5f, 0f, new Vector2(-2f * tkMargin, TkH()), new Vector2(0f, tkBottom));
            Component img;
            GameObject bg = MakeImage(tkRoot.transform, "BG", tkBg, out img);
            SetV2(bg.transform, "anchorMin", new Vector2(0f, 0f)); SetV2(bg.transform, "anchorMax", new Vector2(1f, 1f)); SetV2(bg.transform, "offsetMin", new Vector2(0f, 0f)); SetV2(bg.transform, "offsetMax", new Vector2(0f, 0f));
            GameObject view = MakeRect(tkRoot.transform, "View");
            SetV2(view.transform, "anchorMin", new Vector2(0f, 0f)); SetV2(view.transform, "anchorMax", new Vector2(1f, 1f)); SetV2(view.transform, "pivot", new Vector2(0.5f, 0.5f));
            SetV2(view.transform, "offsetMin", new Vector2(LabelW(), 0f)); SetV2(view.transform, "offsetMax", new Vector2(0f, 0f));
            Type mask = FindType("UnityEngine.UI.RectMask2D");
            if (mask != null) view.AddComponent(mask);
            GameObject sc = MakeRect(view.transform, "Scroller");
            tkScroller = sc.transform;
            if (tkPaged) { if (Two) BuildPagesTwo(); else BuildPages(view.transform); return; }

            // lay the segments out; repeat the whole run so the loop is seamless
            string sep = "     <color=" + HexRgb(tkAccent) + ">" + tkSep + "</color>     ";
            float x = 0f; bool ok = true;
            foreach (Seg sg in segs)
            {
                Component t = MakeTmp(tkScroller, "seg", string.Join(sep, sg.items.ToArray()), tkFont, tkText, "MidlineLeft", true);
                if (t == null) { ok = false; break; }
                float w = PrefWidth(t);
                if (w < 2f) ok = false;
                sg.start = x; sg.width = w + 40f + tkGap;
                Rect(t.transform, 0f, 0f, 0f, 1f, 0f, 0.5f, new Vector2(w + 20f, 0f), new Vector2(x + 20f, 0f));
                GameObject dv = MakeImage(tkScroller, "div", sg.col, out img);
                Rect(dv.transform, 0f, 0.5f, 0f, 0.5f, 0.5f, 0.5f, new Vector2(4f, tkHeight * 0.55f), new Vector2(x - tkGap * 0.5f + 20f, 0f));
                x += sg.width;
            }
            tkTotal = x;
            if (!ok || tkTotal < 10f) { if (tkTries++ < 20) { tkDirty = true; } else { Logger.LogWarning("SCOREBUG ticker: could not measure text (TextMeshPro missing?)"); } return; }
            int copies = Mathf.Max(2, Mathf.CeilToInt(2100f / tkTotal) + 1);
            for (int cI = 1; cI < copies; cI++)
            {
                float off = tkTotal * cI;
                foreach (Seg sg in segs)
                {
                    Component t = MakeTmp(tkScroller, "seg", string.Join(sep, sg.items.ToArray()), tkFont, tkText, "MidlineLeft", true);
                    float w = PrefWidth(t);
                    Rect(t.transform, 0f, 0f, 0f, 1f, 0f, 0.5f, new Vector2(w + 20f, 0f), new Vector2(off + sg.start + 20f, 0f));
                    GameObject dv = MakeImage(tkScroller, "div", sg.col, out img);
                    Rect(dv.transform, 0f, 0.5f, 0f, 0.5f, 0.5f, 0.5f, new Vector2(4f, tkHeight * 0.55f), new Vector2(off + sg.start - tkGap * 0.5f + 20f, 0f));
                }
            }
            Rect(tkScroller, 0f, 0f, 0f, 1f, 0f, 0.5f, new Vector2(tkTotal * copies, 0f), new Vector2(0f, 0f));

            MakeLabel();
            if (tkX > tkTotal) tkX = 0f;
            tkDirty = false;
            Logger.LogInfo("SCOREBUG ticker built: total width " + (int)tkTotal + " x" + copies);
        }

        Component BoxTxt(Transform parent, string name, string align, float ax0, float ay0, float ax1, float ay1, float offMinX, float offMaxX, bool auto)
        {
            float bf = BoxFont();
            Component t = MakeTmp(parent, name, "", bf, new Color(0.05f, 0.06f, 0.08f, 1f), align, true);
            if (t == null) return null;
            SetV2(t.transform, "anchorMin", new Vector2(ax0, ay0)); SetV2(t.transform, "anchorMax", new Vector2(ax1, ay1));
            SetV2(t.transform, "offsetMin", new Vector2(offMinX, 0f)); SetV2(t.transform, "offsetMax", new Vector2(offMaxX, 0f));
            if (auto)
            {
                PropertyInfo ai = t.GetType().GetProperty("enableAutoSizing"); if (ai != null) ai.SetValue(t, true, null);
                PropertyInfo mn = t.GetType().GetProperty("fontSizeMin"); if (mn != null) mn.SetValue(t, bf * 0.5f, null);
                PropertyInfo mx = t.GetType().GetProperty("fontSizeMax"); if (mx != null) mx.SetValue(t, bf, null);
            }
            return t;
        }

        void ShowBox(Seg sg)
        {
            bool two2 = sg.b2.Length > 0 && !FitOne;
            string oneTxt = FitOne ? (sg.b1 + " " + sg.b2).Trim() : sg.b1;
            float rw = sg.br.Length > 0 ? 62f : 6f;
            SetTextOf(tkBoxA, two2 ? sg.b1 : ""); SetTextOf(tkBoxB, two2 ? sg.b2 : ""); SetTextOf(tkBoxS, two2 ? "" : oneTxt); SetTextOf(tkBoxR, sg.br);
            if (tkBoxA != null) SetV2(tkBoxA.transform, "offsetMax", new Vector2(-rw, 0f));
            if (tkBoxB != null) SetV2(tkBoxB.transform, "offsetMax", new Vector2(-rw, 0f));
            if (tkLabelImg != null) SetColor(tkLabelImg, tkBox);
            Color s = sg.col; float lum = 0.299f * s.r + 0.587f * s.g + 0.114f * s.b;
            Color fg = new Color(1f, 1f, 1f, 1f);
            Color onAccent = lum > 0.45f ? new Color(0.05f, 0.06f, 0.08f, 1f) : new Color(1f, 1f, 1f, 1f);
            if (tkBoxA != null) SetColor(tkBoxA, fg); if (tkBoxB != null) SetColor(tkBoxB, fg); if (tkBoxS != null) SetColor(tkBoxS, fg); if (tkBoxR != null) SetColor(tkBoxR, onAccent);
            if (tkStripImg != null) SetColor(tkStripImg, new Color(s.r, s.g, s.b, 0.4f));
            if (tkTabGo != null) { tkTabGo.SetActive(sg.br.Length > 0); if (tkTabImg != null) SetColor(tkTabImg, s); }
            if (tkMarkGo != null)
            {
                tkMarkGo.SetActive(sg.hl > 0);
                if (sg.hl > 0)
                {
                    SetV2(tkMarkGo.transform, "anchorMin", new Vector2(0f, sg.hl == 1 ? 0.5f : 0f)); SetV2(tkMarkGo.transform, "anchorMax", new Vector2(0f, sg.hl == 1 ? 1f : 0.5f));
                    if (tkMarkImg != null) SetColor(tkMarkImg, s);
                }
            }
        }

        // two-row body: every page has two lines of text, and the box on the left holds the score / section name
        void BuildPagesTwo()
        {
            pgObjs.Clear(); pgW.Clear();
            float lw = LabelW();
            SetV2(tkScroller, "anchorMin", new Vector2(0f, 0f)); SetV2(tkScroller, "anchorMax", new Vector2(1f, 1f)); SetV2(tkScroller, "pivot", new Vector2(0.5f, 0.5f));
            SetV2(tkScroller, "offsetMin", new Vector2(0f, 0f)); SetV2(tkScroller, "offsetMax", new Vector2(0f, 0f));
            pgVW = 1700f;
            try { object r = tkRoot.transform.GetType().GetProperty("rect").GetValue(tkRoot.transform, null); float rw = (float)r.GetType().GetProperty("width").GetValue(r, null); if (rw > 200f) pgVW = rw - lw; } catch { }
            float avail = pgVW - 40f;
            string sep = "    <color=#5D6A7A>" + tkSep2 + "</color>    ";
            bool ok = true;
            bool one = true; foreach (Seg sg1 in segs) if (sg1.r2.Count > 0) one = false;   // no page uses a second line: one big centred line
            float fs = one ? (tkFit ? BoxFont() : (tkFont1 > 0f ? tkFont1 : tkHeight2 * 0.62f)) : tkFont;
            foreach (Seg sg in segs)
            {
                GameObject pg = MakeRect(tkScroller, "page");
                SetV2(pg.transform, "anchorMin", new Vector2(0f, 0f)); SetV2(pg.transform, "anchorMax", new Vector2(1f, 1f)); SetV2(pg.transform, "pivot", new Vector2(0.5f, 0.5f));
                SetV2(pg.transform, "offsetMin", new Vector2(0f, 0f)); SetV2(pg.transform, "offsetMax", new Vector2(0f, 0f));
                Component a = MakeTmp(pg.transform, "r1", string.Join(sep, sg.r1.ToArray()), fs, tkText, "MidlineLeft", true);
                Component b = MakeTmp(pg.transform, "r2", string.Join(sep, sg.r2.ToArray()), fs, tkText, "MidlineLeft", true);
                if (a == null || b == null) { ok = false; break; }
                float wa = PrefWidth(a), wb = PrefWidth(b);
                float k = 1f;
                if (avail > 100f) { if (wa > avail) k = Mathf.Min(k, avail / wa); if (wb > avail) k = Mathf.Min(k, avail / wb); }
                if (k < 0.999f)
                {
                    k = Mathf.Max(0.6f, k);
                    PropertyInfo fsz = a.GetType().GetProperty("fontSize");
                    if (fsz != null) { fsz.SetValue(a, fs * k, null); fsz.SetValue(b, fs * k, null); wa = PrefWidth(a); wb = PrefWidth(b); }
                }
                float w = Mathf.Max(wa, wb);
                if (w < 2f) ok = false;
                Rect(a.transform, 0f, one ? 0f : 0.5f, 0f, 1f, 0f, 0.5f, new Vector2(wa + 20f, 0f), new Vector2(0f, 0f));
                Rect(b.transform, 0f, 0f, 0f, 0.5f, 0f, 0.5f, new Vector2(wb + 20f, 0f), new Vector2(0f, 0f));
                pgObjs.Add(pg); pgW.Add(w);
            }
            if (!ok) { if (tkTries++ < 20) tkDirty = true; else Logger.LogWarning("SCOREBUG ticker: could not measure text (TextMeshPro missing?)"); return; }
            Component limg, bimg, timg;
            if (!one)
            {
            GameObject band = MakeImage(tkRoot.transform, "Band", new Color(1f, 1f, 1f, 0.05f), out bimg);
            SetV2(band.transform, "anchorMin", new Vector2(0f, 0.5f)); SetV2(band.transform, "anchorMax", new Vector2(1f, 1f));
            SetV2(band.transform, "offsetMin", new Vector2(lw, 0f)); SetV2(band.transform, "offsetMax", new Vector2(0f, 0f));
            band.transform.SetSiblingIndex(1);
            }
            GameObject top = MakeImage(tkRoot.transform, "TopLine", tkAccent, out timg);
            SetV2(top.transform, "anchorMin", new Vector2(0f, 1f)); SetV2(top.transform, "anchorMax", new Vector2(1f, 1f));
            SetV2(top.transform, "offsetMin", new Vector2(0f, -2f)); SetV2(top.transform, "offsetMax", new Vector2(0f, 0f));
            if (!one)
            {
                GameObject ln = MakeImage(tkRoot.transform, "RowLine", new Color(1f, 1f, 1f, 0.14f), out limg);
                SetV2(ln.transform, "anchorMin", new Vector2(0f, 0.5f)); SetV2(ln.transform, "anchorMax", new Vector2(1f, 0.5f));
                SetV2(ln.transform, "offsetMin", new Vector2(lw, -0.5f)); SetV2(ln.transform, "offsetMax", new Vector2(0f, 0.5f));
            }
            MakeLabel();
            if (pgIdx >= segs.Count) pgIdx = 0;
            pgPhase = 0; pgT = 0f;
            ShowPage(pgIdx);
            tkTotal = 1f; tkDirty = false;
            Logger.LogInfo("SCOREBUG ticker built (two-row): " + segs.Count + " page(s), view width " + (int)pgVW);
        }

        void MakeLabel()
        {
            Component img;
            GameObject lb = MakeImage(tkRoot.transform, "Label", tkAccent, out tkLabelImg);
            Rect(lb.transform, 0f, 0f, 0f, 1f, 0f, 0.5f, new Vector2(LabelW(), 0f), new Vector2(0f, 0f));
            if (Two)
            {
                GameObject stp = MakeImage(lb.transform, "Strip", tkAccent, out tkStripImg);
                Rect(stp.transform, 0f, 0f, 0f, 1f, 0f, 0.5f, new Vector2(5f, 0f), new Vector2(0f, 0f));
                GameObject tab = MakeImage(lb.transform, "Tab", tkAccent, out tkTabImg);
                Rect(tab.transform, 1f, 0f, 1f, 1f, 1f, 0.5f, new Vector2(58f, 0f), new Vector2(0f, 0f));
                tkTabGo = tab;
                tkBoxA = BoxTxt(lb.transform, "A", "MidlineLeft", 0f, 0.5f, 1f, 1f, 16f, -6f, true);
                tkBoxB = BoxTxt(lb.transform, "B", "MidlineLeft", 0f, 0f, 1f, 0.5f, 16f, -6f, true);
                tkBoxS = BoxTxt(lb.transform, "S", "Midline", 0f, 0f, 1f, 1f, 12f, -8f, true);
                tkBoxR = BoxTxt(lb.transform, "R", "Midline", 1f, 0f, 1f, 1f, -58f, 0f, false);
                GameObject mk = MakeImage(lb.transform, "Mark", new Color(0.05f, 0.06f, 0.08f, 1f), out tkMarkImg);
                Rect(mk.transform, 0f, 0.5f, 0f, 1f, 0f, 0.5f, new Vector2(5f, 0f), new Vector2(0f, 0f));
                tkMarkGo = mk;
                return;
            }
            tkLabelTxt = MakeTmp(lb.transform, "Txt", "", tkFont, new Color(0.05f, 0.06f, 0.08f, 1f), "Midline", true);
            if (tkLabelTxt != null)
            {
                SetV2(tkLabelTxt.transform, "anchorMin", new Vector2(0f, 0f)); SetV2(tkLabelTxt.transform, "anchorMax", new Vector2(1f, 1f));
                SetV2(tkLabelTxt.transform, "offsetMin", new Vector2(4f, 0f)); SetV2(tkLabelTxt.transform, "offsetMax", new Vector2(-4f, 0f));
                PropertyInfo ai = tkLabelTxt.GetType().GetProperty("enableAutoSizing"); if (ai != null) ai.SetValue(tkLabelTxt, true, null);
                PropertyInfo mn = tkLabelTxt.GetType().GetProperty("fontSizeMin"); if (mn != null) mn.SetValue(tkLabelTxt, tkFont * 0.55f, null);
                PropertyInfo mx = tkLabelTxt.GetType().GetProperty("fontSizeMax"); if (mx != null) mx.SetValue(tkLabelTxt, tkFont, null);
            }
        }


        // ---- paged mode: one segment = one page. It sits (or scrolls if too long), then slides up to the next page.
        void BuildPages(Transform view)
        {
            pgObjs.Clear(); pgW.Clear();
            SetV2(tkScroller, "anchorMin", new Vector2(0f, 0f)); SetV2(tkScroller, "anchorMax", new Vector2(1f, 1f)); SetV2(tkScroller, "pivot", new Vector2(0.5f, 0.5f));
            SetV2(tkScroller, "offsetMin", new Vector2(0f, 0f)); SetV2(tkScroller, "offsetMax", new Vector2(0f, 0f));
            string sep = "     <color=" + HexRgb(tkAccent) + ">" + tkSep + "</color>     ";
            bool ok = true;
            foreach (Seg sg in segs)
            {
                Component t = MakeTmp(tkScroller, "page", string.Join(sep, sg.items.ToArray()), tkFont, tkText, "MidlineLeft", true);
                if (t == null) { ok = false; break; }
                float w = PrefWidth(t);
                if (w < 2f) ok = false;
                Rect(t.transform, 0f, 0f, 0f, 1f, 0f, 0.5f, new Vector2(w + 20f, 0f), new Vector2(20f, 0f));
                pgObjs.Add(t.gameObject); pgW.Add(w);
            }
            if (!ok) { if (tkTries++ < 20) tkDirty = true; else Logger.LogWarning("SCOREBUG ticker: could not measure text (TextMeshPro missing?)"); return; }
            // width of the area the text moves in
            pgVW = 1700f;
            try { object r = tkRoot.transform.GetType().GetProperty("rect").GetValue(tkRoot.transform, null); float rw = (float)r.GetType().GetProperty("width").GetValue(r, null); if (rw > 200f) pgVW = rw - tkLabelW; } catch { }
            MakeLabel();
            if (pgIdx >= segs.Count) pgIdx = 0;
            pgPhase = 0; pgT = 0f;
            ShowPage(pgIdx);
            tkTotal = 1f; tkDirty = false;
            Logger.LogInfo("SCOREBUG ticker built (paged): " + segs.Count + " page(s), view width " + (int)pgVW);
        }

        void ShowPage(int i)
        {
            pgIdx = i;
            for (int k = 0; k < pgObjs.Count; k++) if (pgObjs[k] != null) pgObjs[k].SetActive(k == i);
            SetV2(pgObjs[i].transform, "anchoredPosition", new Vector2(20f, 0f));
            tkLabelIdx = i;
            if (Two) { ShowBox(segs[i]); return; }
            SetTextOf(tkLabelTxt, segs[i].name);
            if (tkLabelImg != null) SetColor(tkLabelImg, segs[i].col);
            if (tkLabelTxt != null) { Color s = segs[i].col; float lum = 0.299f * s.r + 0.587f * s.g + 0.114f * s.b; SetColor(tkLabelTxt, lum > 0.45f ? new Color(0.05f, 0.06f, 0.08f, 1f) : new Color(1f, 1f, 1f, 1f)); }
        }

        void UpdatePages(float dt)
        {
            if (pgObjs.Count == 0 || pgIdx >= pgObjs.Count || pgObjs[pgIdx] == null) return;
            pgT += dt;
            float travel = Mathf.Max(0f, pgW[pgIdx] + 40f - pgVW);
            float trans = 0.35f;
            Transform pg = pgObjs[pgIdx].transform;
            if (pgPhase == 0)
            {
                if (pgT >= (travel > 0f ? tkEdge : tkHold)) { pgT = 0f; pgPhase = travel > 0f ? 1 : 3; }
            }
            else if (pgPhase == 1)
            {
                float d = tkSpeed * pgT;
                if (d >= travel) { d = travel; pgT = 0f; pgPhase = 2; }
                SetV2(pg, "anchoredPosition", new Vector2(20f - d, 0f));
            }
            else if (pgPhase == 2)
            {
                if (pgT >= tkEdge) { pgT = 0f; pgPhase = 3; }
            }
            else if (pgPhase == 3)
            {
                float f = Mathf.Clamp01(pgT / trans); f = f * f;
                SetV2(tkScroller, "anchoredPosition", new Vector2(0f, TkH() * f));
                if (pgT >= trans)
                {
                    ShowPage((pgIdx + 1) % segs.Count);
                    pgT = 0f; pgPhase = 4;
                    SetV2(tkScroller, "anchoredPosition", new Vector2(0f, -TkH()));
                }
            }
            else
            {
                float f = Mathf.Clamp01(pgT / trans); f = 1f - (1f - f) * (1f - f);
                SetV2(tkScroller, "anchoredPosition", new Vector2(0f, -TkH() * (1f - f)));
                if (pgT >= trans) { SetV2(tkScroller, "anchoredPosition", new Vector2(0f, 0f)); pgT = 0f; pgPhase = 0; }
            }
        }

        bool BarVisible()
        {
            Component cg = GetC("mainWindow_CG");
            if (cg == null) return false;
            if (!cg.gameObject.activeInHierarchy) return false;
            PropertyInfo a = cg.GetType().GetProperty("alpha");
            if (a != null && a.PropertyType == typeof(float) && (float)a.GetValue(cg, null) < 0.05f) return false;
            return true;
        }

        void UpdateTicker()
        {
            if (Time.realtimeSinceStartup >= nextTkCheck)
            {
                nextTkCheck = Time.realtimeSinceStartup + 1f;
                try
                {
                    string path = Path.Combine(dir, "ticker.txt");
                    DateTime t = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                    if (t != tkFileTime) { tkFileTime = t; LoadTicker(); }
                }
                catch { }
            }
            Component cg = GetC("mainWindow_CG");
            if (!tickerOn || segs.Count == 0 || cg == null) { if (tkRoot != null && tkRoot.activeSelf) tkRoot.SetActive(false); return; }
            if (tkRoot == null || tkDirty)
            {
                Transform par = cg.transform.parent;
                if (par == null) return;
                BuildTicker(par);
                if (tkRoot == null) return;
            }
            bool show = tkAlways || BarVisible();
            if (tkRoot.activeSelf != show) tkRoot.SetActive(show);
            if (!show || tkScroller == null) return;
            if (tkPaged) { UpdatePages(Time.unscaledDeltaTime); return; }
            if (tkTotal < 10f) return;
            tkX -= tkSpeed * Time.unscaledDeltaTime;
            if (tkX <= -tkTotal) tkX += tkTotal;
            SetV2(tkScroller, "anchoredPosition", new Vector2(tkX, 0f));
            float p = -tkX + 24f; if (p >= tkTotal) p -= tkTotal;
            for (int i = 0; i < segs.Count; i++)
            {
                if (p >= segs[i].start && p < segs[i].start + segs[i].width)
                {
                    if (i != tkLabelIdx)
                    {
                        tkLabelIdx = i;
                        SetTextOf(tkLabelTxt, segs[i].name);
                        if (tkLabelImg != null) SetColor(tkLabelImg, segs[i].col);
                        if (tkLabelTxt != null) { Color s = segs[i].col; float lum = 0.299f * s.r + 0.587f * s.g + 0.114f * s.b; SetColor(tkLabelTxt, lum > 0.45f ? new Color(0.05f, 0.06f, 0.08f, 1f) : new Color(1f, 1f, 1f, 1f)); }
                    }
                    break;
                }
            }
        }

        static GameObject MakeImage(Transform parent, string name, Color col, out Component img)
        {
            img = null;
            Type imgT = FindType("UnityEngine.UI.Image");
            if (imgT == null) return null;
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            img = go.AddComponent(imgT);
            SetColor(img, col);
            PropertyInfo rc = imgT.GetProperty("raycastTarget");
            if (rc != null) rc.SetValue(img, false, null);
            return go;
        }

        static readonly Dictionary<Type, Dictionary<string, PropertyInfo>> propCache = new Dictionary<Type, Dictionary<string, PropertyInfo>>();
        static PropertyInfo CachedProp(object o, string prop)
        {
            Type t = o.GetType(); Dictionary<string, PropertyInfo> d; if (!propCache.TryGetValue(t, out d)) { d = new Dictionary<string, PropertyInfo>(); propCache[t] = d; }
            PropertyInfo p; if (!d.TryGetValue(prop, out p)) { p = t.GetProperty(prop); d[prop] = p; } return p;
        }
        static void SetV2(object o, string prop, Vector2 v)
        {
            PropertyInfo p = CachedProp(o, prop);
            if (p != null) p.SetValue(o, v, null);
        }

        static Vector2 GetV2(object o, string prop)
        {
            PropertyInfo p = CachedProp(o, prop);
            return p == null ? new Vector2(0, 0) : (Vector2)p.GetValue(o, null);
        }

        void BuildPanels()
        {
            panelsDirty = false;
            foreach (GameObject g in madePanels) if (g != null) UnityEngine.Object.Destroy(g);
            madePanels.Clear();
            if (byPath.Count == 0) BuildIndex();
            foreach (PanelSpec ps in panelSpecs)
            {
                List<Transform> list = Resolve(ps.parent);
                if (list == null || list.Count == 0) { Logger.LogWarning("SCOREBUG panel: no piece named '" + ps.parent + "'"); continue; }
                foreach (Transform parent in list)
                {
                    Component img;
                    GameObject go = MakeImage(parent, "SB_Panel", ps.col, out img);
                    if (go == null) continue;
                    Transform rt = go.transform;
                    SetV2(rt, "anchorMin", new Vector2(0f, 0f));
                    SetV2(rt, "anchorMax", new Vector2(1f, 1f));
                    SetV2(rt, "offsetMin", new Vector2(-ps.l, -ps.b));
                    SetV2(rt, "offsetMax", new Vector2(ps.r, ps.t));
                    int at = 0;
                    if (ps.above)
                    {
                        for (int ci = 0; ci < parent.childCount; ci++)
                        {
                            Transform ch = parent.GetChild(ci);
                            if (ch != null && ch.name == "Team Logo Mask") { at = ch.GetSiblingIndex() + 1; break; }
                        }
                    }
                    rt.SetSiblingIndex(at);
                    madePanels.Add(go);
                }
            }
            Logger.LogInfo("SCOREBUG built " + madePanels.Count + " extra panel(s)");
        }


        // pc_top_gap: the play-clock box's TOP edge sits this many units below the bottom of the ball-spot digits (its bottom edge stays put). "off" = leave it.
        void PcTrimTop()
        {
            if (pcPanel == null) return;
            Transform r = pcPanel.transform, par = r.parent;
            SetV2(r, "sizeDelta", pcOrigSize); SetV2(r, "anchoredPosition", pcOrigPos);        // always measure from the untrimmed box
            if (pcTopGap < 0f || par == null) return;
            Component yl = GetC("yardline_Txt"); if (yl == null || !yl.gameObject.activeInHierarchy) return;
            PropertyInfo tbp = yl.GetType().GetProperty("textBounds"); if (tbp == null) return;
            Bounds b = (Bounds)tbp.GetValue(yl, null);
            float spotBottom = par.InverseTransformPoint(yl.transform.TransformPoint(new Vector3(b.center.x, b.min.y, b.center.z))).y;
            MethodInfo gc = r.GetType().GetMethod("GetWorldCorners", new Type[] { typeof(Vector3[]) }); if (gc == null) return;
            Vector3[] c = new Vector3[4]; gc.Invoke(r, new object[] { c });
            float bottom = par.InverseTransformPoint(c[0]).y, topOld = par.InverseTransformPoint(c[1]).y;
            float topNew = spotBottom - pcTopGap;
            if (topNew - bottom < 12f) return;                                                  // never squash the box away
            SetV2(r, "sizeDelta", new Vector2(pcOrigSize.x, pcOrigSize.y + (topNew - topOld)));
            SetV2(r, "anchoredPosition", new Vector2(pcOrigPos.x, pcOrigPos.y + (topNew - topOld) * 0.5f));
        }

        void ApplyPlayClockBox()
        {
            Component txt = GetC("playClock_Txt");
            if (!pcBox || txt == null)
            {
                if (pcPanel != null) pcPanel.SetActive(false);
                return;
            }
            if (pcPanel == null)
            {
                Transform tt = txt.transform;
                pcPanel = MakeImage(tt.parent, "SB_PlayClockBox", pcNormalBg, out pcPanelImg);
                if (pcPanel == null) return;
                Transform r = pcPanel.transform;
                SetV2(r, "anchorMin", GetV2(tt, "anchorMin"));
                SetV2(r, "anchorMax", GetV2(tt, "anchorMax"));
                SetV2(r, "pivot", GetV2(tt, "pivot"));
                Vector2 pv = GetV2(tt, "pivot"), pos = GetV2(tt, "anchoredPosition"), size = GetV2(tt, "sizeDelta");
                float px = pcPad, py = pcPad * 0.6f;
                SetV2(r, "sizeDelta", new Vector2(size.x + 2f * px, size.y + 2f * py));
                SetV2(r, "anchoredPosition", new Vector2(pos.x + px * (2f * pv.x - 1f), pos.y + py * (2f * pv.y - 1f)));
                r.SetSiblingIndex(tt.GetSiblingIndex());
                pcOrigSize = GetV2(r, "sizeDelta"); pcOrigPos = GetV2(r, "anchoredPosition");
            }
            bool on = txt.gameObject.activeInHierarchy;
            if (pcPanel.activeSelf != on) pcPanel.SetActive(on);
            if (!on) return;
            try { PcTrimTop(); } catch (Exception e) { if (warned.Add("pctrim")) Logger.LogWarning("SCOREBUG pc_top_gap failed: " + e.Message); }
            string str = "";
            PropertyInfo tp = txt.GetType().GetProperty("text");
            if (tp != null) str = tp.GetValue(txt, null) as string ?? "";
            int secs = 99;
            string digits = "";
            foreach (char ch in str) if (ch >= '0' && ch <= '9') digits += ch;
            if (digits.Length > 0) int.TryParse(digits, out secs);
            bool warn = secs <= (int)pcWarn;
            Color bg = warn ? pcWarnBg : pcNormalBg, fg = warn ? pcWarnText : pcNormalText;
            if (Differs(bg, GetColor(pcPanelImg))) SetColor(pcPanelImg, bg);
            if (Differs(fg, GetColor(txt))) SetColor(txt, fg);
        }

        readonly Dictionary<string, UnityEngine.Object> fontCache = new Dictionary<string, UnityEngine.Object>();

        object FindFont(string name)
        {
            Type fa = FindType("TMPro.TMP_FontAsset");
            if (fa == null || name.Length == 0) return null;
            UnityEngine.Object cached;
            if (fontCache.TryGetValue(name, out cached) && cached != null) return cached;
            foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(fa))
                if (string.Equals(o.name, name, StringComparison.OrdinalIgnoreCase)) { fontCache[name] = o; return o; }
            if (warned.Add("font:" + name)) Logger.LogWarning("SCOREBUG font '" + name + "' not found (see hierarchy.txt for names)");
            return null;
        }

        void ApplyFont()
        {
            // text must never wrap onto a second line when a font or size makes it wider
            string[] allTxt = { "homeTeam_Txt", "awayTeam_Txt", "homeScore_Txt", "awayScore_Txt", "quarter_Txt", "gameClock_Txt", "playClock_Txt", "downAndDistance_Txt", "yardline_Txt" };
            foreach (string f in allTxt)
            {
                Component t = GetC(f);
                if (t == null) continue;
                int id = Key(t);
                if (noWrapDone.Add(id)) NoWrap(t);
            }
            if (fontDoneVersion == fontCfgVersion) return;
            fontDoneVersion = fontCfgVersion;
            SetFonts(nameF, fontNames.Length > 0 ? fontNames : fontName);
            SetFonts(scoreF, fontScores.Length > 0 ? fontScores : fontName);
            SetFonts(new[] { "quarter_Txt", "gameClock_Txt", "playClock_Txt" }, fontClock.Length > 0 ? fontClock : fontName);
            SetFonts(new[] { "downAndDistance_Txt", "yardline_Txt" }, fontDd.Length > 0 ? fontDd : fontName);
        }

        void SetFonts(string[] fieldNames, string name)
        {
            object asset = name.Length > 0 ? FindFont(name) : null;
            foreach (string f in fieldNames)
            {
                Component t = GetC(f);
                if (t == null) continue;
                PropertyInfo p = t.GetType().GetProperty("font");
                if (p == null) continue;
                int id = Key(t);
                try
                {
                    if (!origFontAsset.ContainsKey(id)) origFontAsset[id] = p.GetValue(t, null);
                    object want = asset != null ? asset : origFontAsset[id];
                    if (want != null) p.SetValue(t, want, null);
                }
                catch { }
            }
        }

        static void NoWrap(Component t)
        {
            try
            {
                PropertyInfo m = t.GetType().GetProperty("textWrappingMode");
                if (m != null && m.PropertyType.IsEnum) { m.SetValue(t, Enum.ToObject(m.PropertyType, 0), null); return; }
                PropertyInfo w = t.GetType().GetProperty("enableWordWrapping");
                if (w != null) w.SetValue(t, false, null);
            }
            catch { }
        }

        static Type FindType(string full)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try { t = a.GetType(full); } catch { }
                if (t != null) return t;
            }
            return null;
        }

        // ---------------------------------------------------------------- colour helpers (work for both UI images and TextMeshPro text)
        static int Key(UnityEngine.Object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }

        static Color GetColor(Component c)
        {
            PropertyInfo p = c.GetType().GetProperty("color");
            return p == null ? new Color(1, 1, 1, 1) : (Color)p.GetValue(c, null);
        }

        static void SetColor(Component c, Color v)
        {
            PropertyInfo p = c.GetType().GetProperty("color");
            if (p != null) p.SetValue(c, v, null);
        }

        static bool Differs(Color a, Color b)
        {
            return Math.Abs(a.r - b.r) > 0.002f || Math.Abs(a.g - b.g) > 0.002f || Math.Abs(a.b - b.b) > 0.002f || Math.Abs(a.a - b.a) > 0.002f;
        }

        // ---------------------------------------------------------------- hierarchy dump
        void DumpHierarchy()
        {
            Component cg = GetC("mainWindow_CG");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Score bar layout. Use these names with: hide_object NAME   (and the groups listed in scorebug.txt)");
            sb.AppendLine("format: name  [active]  components  | rect: anchoredPos size | text/colour details");
            sb.AppendLine();
            if (cg != null) Walk(cg.transform, 0, sb);
            sb.AppendLine();
            sb.AppendLine("Named elements the game keeps references to:");
            foreach (KeyValuePair<string, FieldInfo> kv in fields)
            {
                object v = null; try { v = kv.Value.GetValue(mgr); } catch { }
                Component c = v as Component;
                if (c != null) sb.AppendLine("  " + kv.Key + " -> " + c.gameObject.name + " (" + c.GetType().Name + ")");
            }
            Type fa = FindType("TMPro.TMP_FontAsset");
            if (fa != null)
            {
                sb.AppendLine();
                sb.AppendLine("Fonts you can use with 'font NAME':");
                List<string> names = new List<string>();
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(fa)) if (!names.Contains(o.name)) names.Add(o.name);
                names.Sort();
                foreach (string n in names) sb.AppendLine("  " + n);
            }
            File.WriteAllText(hierPath, sb.ToString());
            Logger.LogInfo("SCOREBUG wrote " + hierPath);
        }

        void Walk(Transform t, int depth, StringBuilder sb)
        {
            if (depth > 12) return;
            string ind = new string(' ', depth * 2);
            StringBuilder comps = new StringBuilder();
            string extra = "";
            foreach (Component c in t.GetComponents<Component>())
            {
                if (c == null) continue;
                string tn = c.GetType().Name;
                if (tn == "RectTransform" || tn == "Transform" || tn == "CanvasRenderer") continue;
                if (comps.Length > 0) comps.Append(",");
                comps.Append(tn);
                try
                {
                    PropertyInfo tp = c.GetType().GetProperty("text");
                    if (tp != null && tp.PropertyType == typeof(string)) extra += " text='" + tp.GetValue(c, null) + "'";
                    PropertyInfo fs = c.GetType().GetProperty("fontSize");
                    if (fs != null) extra += " size=" + fs.GetValue(c, null);
                    PropertyInfo fp = c.GetType().GetProperty("font");
                    if (fp != null) { UnityEngine.Object fo = fp.GetValue(c, null) as UnityEngine.Object; if (fo != null) extra += " font=" + fo.name; }
                    PropertyInfo cp = c.GetType().GetProperty("color");
                    if (cp != null && cp.PropertyType == typeof(Color)) { Color k = (Color)cp.GetValue(c, null); extra += " color=" + Hex(k); }
                    PropertyInfo sp = c.GetType().GetProperty("sprite");
                    if (sp != null) { UnityEngine.Object so = sp.GetValue(c, null) as UnityEngine.Object; if (so != null) extra += " sprite=" + so.name; }
                    PropertyInfo tx = c.GetType().GetProperty("texture");
                    if (tx != null && c.GetType().Name == "RawImage") { UnityEngine.Object to = tx.GetValue(c, null) as UnityEngine.Object; if (to != null) extra += " texture=" + to.name; }
                }
                catch { }
            }
            string rect = "";
            try
            {
                PropertyInfo ap = t.GetType().GetProperty("anchoredPosition");
                PropertyInfo sd = t.GetType().GetProperty("sizeDelta");
                if (ap != null && sd != null)
                {
                    Vector2 a = (Vector2)ap.GetValue(t, null), s = (Vector2)sd.GetValue(t, null);
                    rect = " | rect: " + a.x.ToString("0.#") + "," + a.y.ToString("0.#") + " size " + s.x.ToString("0.#") + "x" + s.y.ToString("0.#");
                    PropertyInfo amn = t.GetType().GetProperty("anchorMin"), amx = t.GetType().GetProperty("anchorMax"), pv = t.GetType().GetProperty("pivot");
                    if (amn != null && amx != null && pv != null)
                    {
                        Vector2 mn = (Vector2)amn.GetValue(t, null), mx = (Vector2)amx.GetValue(t, null), pp = (Vector2)pv.GetValue(t, null);
                        rect += " anchor " + mn.x.ToString("0.##") + "," + mn.y.ToString("0.##") + "-" + mx.x.ToString("0.##") + "," + mx.y.ToString("0.##") + " pivot " + pp.x.ToString("0.##") + "," + pp.y.ToString("0.##");
                    }
                }
            }
            catch { }
            sb.AppendLine(ind + t.name + (t.gameObject.activeSelf ? "" : " [off]") + "  " + comps + rect + extra);
            for (int i = 0; i < t.childCount; i++) { Transform ch = t.GetChild(i); if (walkOnlyActive && !ch.gameObject.activeInHierarchy) continue; Walk(ch, depth + 1, sb); }
        }

        static string Hex(Color c)
        {
            return "#" + ((int)Math.Round(c.r * 255)).ToString("X2") + ((int)Math.Round(c.g * 255)).ToString("X2") + ((int)Math.Round(c.b * 255)).ToString("X2") + "/" + c.a.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }
}
