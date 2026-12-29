// A pose is a set of joint angles in degrees (DESIGN.md: "A pose is a set of joint angles"), measured from
// the canonical stance: standing straight, arms hanging straight down, facing forward.
//
// Sign conventions (the figure's own left and right):
//   PelvisTilt, ChestBend: + leans forward.        PelvisTurn, ChestTwist, HeadTurn: + turns to the right.
//   ChestLean: + leans to the right.              HeadNod: + looks down.
//   ShoulderForward: + raises the arm forward (90 = straight ahead, 180 = straight up).
//   ShoulderSide: + raises the arm out sideways (90 = horizontal).
//   ShoulderTwist: + turns the arm outward about its own length (a bent forearm swings out). Only a quarter of it rolls
//                  the upper arm itself (Rig.UpperArmRollShare); the elbow's hinge takes the rest, so the forearm points
//                  where a full roll would put it while the upper arm, deeper than it is wide, keeps its narrow side to
//                  the front (round 4: full rolls showed the deep side as slab-wide upper arms). Pose files are unchanged.
//   Elbow: + bends the forearm forward and up.     Wrist: + bends the hand forward.
//   ForearmRoll: + turns the palm outward about the forearm's own length (supination: a hanging hand's palm turns
//                  from the thigh to the front); half of it turns the forearm, half the hand (Rig.ForearmRollShare).
//   HipForward: + raises the thigh forward.        HipSide: + spreads the leg outward.
//   Knee: + bends the shin back.                   Ankle: + raises the toes.
// The pelvis drops (or rises) by itself to keep the lowest foot, toe or knee on the deck unless
// Grounded is false (the person on the hook).
//
// Pose file format (INI-like, hand-editable):
//   ; comment            # comment
//   [director_hold]       one section per pose
//   ShoulderSide = 90     a limb key without L/R sets both sides
//   ElbowL = 20           ...with L or R sets one side
//   Grounded = no
// Unknown keys and unparsable values are reported, not silently ignored.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace HelicopterLoading.Figures
{
    public sealed class Pose
    {
        public string Name = "";
        public float PelvisTilt, PelvisTurn, ChestBend, ChestTwist, ChestLean, HeadTurn, HeadNod;
        // Per side: index 0 = left, 1 = right.
        public float[] ShoulderForward = new float[2], ShoulderSide = new float[2], ShoulderTwist = new float[2];
        public float[] Elbow = new float[2], Wrist = new float[2], ForearmRoll = new float[2];
        public float[] HipForward = new float[2], HipSide = new float[2], Knee = new float[2], Ankle = new float[2];
        public bool Grounded = true;

        public static readonly string[] BodyKeys = { "PelvisTilt", "PelvisTurn", "ChestBend", "ChestTwist", "ChestLean", "HeadTurn", "HeadNod" };
        public static readonly string[] LimbKeys = { "ShoulderForward", "ShoulderSide", "ShoulderTwist", "Elbow", "Wrist", "ForearmRoll", "HipForward", "HipSide", "Knee", "Ankle" };

        public Pose Clone()
        {
            var p = (Pose)MemberwiseClone();
            p.ShoulderForward = (float[])ShoulderForward.Clone(); p.ShoulderSide = (float[])ShoulderSide.Clone(); p.ShoulderTwist = (float[])ShoulderTwist.Clone();
            p.Elbow = (float[])Elbow.Clone(); p.Wrist = (float[])Wrist.Clone(); p.ForearmRoll = (float[])ForearmRoll.Clone();
            p.HipForward = (float[])HipForward.Clone(); p.HipSide = (float[])HipSide.Clone(); p.Knee = (float[])Knee.Clone(); p.Ankle = (float[])Ankle.Clone();
            return p;
        }

        float[] Limb(string key)
        {
            switch (key)
            {
                case "ShoulderForward": return ShoulderForward; case "ShoulderSide": return ShoulderSide; case "ShoulderTwist": return ShoulderTwist;
                case "Elbow": return Elbow; case "Wrist": return Wrist; case "ForearmRoll": return ForearmRoll; case "HipForward": return HipForward;
                case "HipSide": return HipSide; case "Knee": return Knee; case "Ankle": return Ankle; default: return null;
            }
        }

        float GetBody(string k)
        {
            switch (k)
            {
                case "PelvisTilt": return PelvisTilt; case "PelvisTurn": return PelvisTurn; case "ChestBend": return ChestBend;
                case "ChestTwist": return ChestTwist; case "ChestLean": return ChestLean; case "HeadTurn": return HeadTurn; default: return HeadNod;
            }
        }

        void SetBody(string k, float v)
        {
            switch (k)
            {
                case "PelvisTilt": PelvisTilt = v; break; case "PelvisTurn": PelvisTurn = v; break; case "ChestBend": ChestBend = v; break;
                case "ChestTwist": ChestTwist = v; break; case "ChestLean": ChestLean = v; break; case "HeadTurn": HeadTurn = v; break; default: HeadNod = v; break;
            }
        }

        /// <summary>Sets one value by its file key (e.g. "ElbowL", "Elbow", "HeadNod"). False if the key is unknown.</summary>
        public bool Set(string key, float value)
        {
            if (Array.IndexOf(BodyKeys, key) >= 0) { SetBody(key, value); return true; }
            var both = Limb(key);
            if (both != null) { both[0] = both[1] = value; return true; }
            if (key.Length > 1)
            {
                char side = key[key.Length - 1];
                var arr = Limb(key.Substring(0, key.Length - 1));
                if (arr != null && (side == 'L' || side == 'R')) { arr[side == 'L' ? 0 : 1] = value; return true; }
            }
            return false;
        }

        /// <summary>The same pose with left and right swapped (turns, twists and leans reversed).</summary>
        public Pose Mirrored(string name = null)
        {
            var p = Clone(); p.Name = name ?? Name + "_mirror";
            p.PelvisTurn = -PelvisTurn; p.ChestTwist = -ChestTwist; p.ChestLean = -ChestLean; p.HeadTurn = -HeadTurn;
            foreach (var k in LimbKeys) { var a = p.Limb(k); float t = a[0]; a[0] = a[1]; a[1] = t; }
            return p;
        }

        /// <summary>
        /// Blends from a to b: the body angles (pelvis, chest, head) move by tBody, the arms and legs by tLimbs, so a
        /// figure can turn its body slowly while its arms move quickly (or the other way round).
        /// </summary>
        public static Pose Blend(Pose a, Pose b, float tBody, float tLimbs)
        {
            var p = a.Clone(); p.Name = tLimbs < 0.5f ? a.Name : b.Name;
            foreach (var k in BodyKeys) p.SetBody(k, Lerp(a.GetBody(k), b.GetBody(k), tBody));
            foreach (var k in LimbKeys)
            {
                var pa = a.Limb(k); var pb = b.Limb(k); var pp = p.Limb(k);
                for (int s = 0; s < 2; s++) pp[s] = Lerp(pa[s], pb[s], tLimbs);
            }
            p.Grounded = tLimbs < 0.5f ? a.Grounded : b.Grounded;
            return p;
        }

        static float Lerp(float a, float b, float t) => a + (b - a) * t;

        public bool ValuesEqual(Pose o, float tol = 1e-4f)
        {
            if (Grounded != o.Grounded) return false;
            foreach (var k in BodyKeys) if (Math.Abs(GetBody(k) - o.GetBody(k)) > tol) return false;
            foreach (var k in LimbKeys) for (int s = 0; s < 2; s++) if (Math.Abs(Limb(k)[s] - o.Limb(k)[s]) > tol) return false;
            return true;
        }

        // ---------------- file ----------------

        public static List<Pose> ParseFile(string text, List<string> errors = null)
        {
            var poses = new List<Pose>(); Pose cur = null; int lineNo = 0;
            foreach (var raw in text.Split('\n'))
            {
                lineNo++;
                string line = raw.Trim();
                int c = line.IndexOfAny(new[] { ';', '#' }); if (c >= 0) line = line.Substring(0, c).Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("[") && line.EndsWith("]")) { cur = new Pose { Name = line.Substring(1, line.Length - 2).Trim() }; poses.Add(cur); continue; }
                int eq = line.IndexOf('=');
                if (eq < 0 || cur == null) { errors?.Add($"line {lineNo}: expected [pose] or key = value: {raw.Trim()}"); continue; }
                string key = line.Substring(0, eq).Trim(), val = line.Substring(eq + 1).Trim();
                if (key.Equals("Grounded", StringComparison.OrdinalIgnoreCase))
                {
                    string v = val.ToLowerInvariant();
                    if (v == "yes" || v == "true" || v == "1") cur.Grounded = true;
                    else if (v == "no" || v == "false" || v == "0") cur.Grounded = false;
                    else errors?.Add($"line {lineNo}: Grounded must be yes or no");
                    continue;
                }
                if (!float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) { errors?.Add($"line {lineNo}: not a number: {val}"); continue; }
                if (!cur.Set(key, f)) errors?.Add($"line {lineNo}: unknown key {key}");
            }
            return poses;
        }

        public static List<Pose> LoadFile(string path, List<string> errors = null) => ParseFile(File.ReadAllText(path), errors);

        /// <summary>Writes poses in the file format, listing only non-zero values (and a limb key once when both sides agree).</summary>
        public static string WriteFile(IEnumerable<Pose> poses)
        {
            var sb = new StringBuilder(); var ci = CultureInfo.InvariantCulture;
            foreach (var p in poses)
            {
                sb.Append('[').Append(p.Name).Append("]\n");
                foreach (var k in BodyKeys) { float v = p.GetBody(k); if (v != 0) sb.Append(k).Append(" = ").Append(v.ToString("0.###", ci)).Append('\n'); }
                foreach (var k in LimbKeys)
                {
                    var a = p.Limb(k);
                    if (a[0] == a[1]) { if (a[0] != 0) sb.Append(k).Append(" = ").Append(a[0].ToString("0.###", ci)).Append('\n'); }
                    else
                    {
                        if (a[0] != 0) sb.Append(k).Append("L = ").Append(a[0].ToString("0.###", ci)).Append('\n');
                        if (a[1] != 0) sb.Append(k).Append("R = ").Append(a[1].ToString("0.###", ci)).Append('\n');
                    }
                }
                if (!p.Grounded) sb.Append("Grounded = no\n");
                sb.Append('\n');
            }
            return sb.ToString();
        }
    }
}
