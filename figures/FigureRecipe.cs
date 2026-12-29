// Recipes for the shipped figures (figures.ini): one section per figure, the section name is its id.
//
//   Source      = mesh#k              the figure to start from (person k of the split mesh; a bare name = person 0)
//   Outfit      = mesh#k              optional: take this figure's texture coordinates (same vertex-order group)
//   Head        = mesh#k              optional: the head donor
//   Graft       = deck | raft         which head graft (deck: carried from Reference to the pose; raft: onto a seated body)
//   Reference   = mesh#k              deck graft: an upright figure of the Source's vertex-order group
//   DonorSeated = yes | no            raft graft: the donor is seated or kneeling (its cut depths use StandingHeight)
//   Ship        = yes | no            no: kept as a recipe but left out of the shipped file (default yes)
//   Mirror      = yes | no            flip left and right after everything else
//   Layout      = person | ship-crew | deck-crew   which paint layout its texture coordinates follow
//   Role        = free tag (hook_rider, director, handler, sailor, officer, ...)
//   Paint       = default paint (texture) name
//   Rig         = standing | static   standing figures get a skeleton and skin weights in the file
//   Facing      = standing | knees | group:mesh#k  how the export finds which way it faces (default: standing for
//                 Rig = standing, knees otherwise; group: best fit of the torso onto an upright figure of the same group)
//   ArmPieces   = mesh#k              optional: a figure of the same vertex-order group whose arms are separate pieces; the
//                 Source's arms (welded to its body) are rigged like those pieces, as the game moves its own arms
//   HeadLift    = number             optional: raise (+) or lower the grafted head, fraction of a standing height
//   StandingHeight = number           height of a standing person in the source mesh's units (default: the figure's own
//                 height when it stands, else 0.026, the game's character scale)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace HelicopterLoading.Figures
{
    public sealed class FigureRecipe
    {
        public string Id = "", Source = "", Outfit, Head, Graft, Reference, Layout = "", Role = "", Paint = "", Facing, ArmPieces;
        public float HeadLift;
        public bool DonorSeated, Mirror, Riggable, Ship = true;
        public float StandingHeight;

        public static readonly string[] Layouts = { "person", "ship-crew", "deck-crew" };

        public static List<FigureRecipe> Parse(string text, List<string> errors)
        {
            var list = new List<FigureRecipe>(); FigureRecipe cur = null; int n = 0;
            foreach (var raw in text.Split('\n'))
            {
                n++;
                string line = raw.Trim();
                int c = line.IndexOfAny(new[] { ';', '#' });
                // '#' also appears in figure specs (mesh#k): only treat it as a comment at the start of a line
                if (c >= 0 && (line[c] == ';' || c == 0)) line = line.Substring(0, c).Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("[") && line.EndsWith("]")) { cur = new FigureRecipe { Id = line.Substring(1, line.Length - 2).Trim() }; list.Add(cur); continue; }
                int eq = line.IndexOf('=');
                if (eq < 0 || cur == null) { errors.Add($"line {n}: expected [id] or key = value"); continue; }
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                switch (k.ToLowerInvariant())
                {
                    case "source": cur.Source = v; break;
                    case "outfit": cur.Outfit = v; break;
                    case "head": cur.Head = v; break;
                    case "graft": cur.Graft = v.ToLowerInvariant(); if (cur.Graft != "deck" && cur.Graft != "raft") errors.Add($"line {n}: Graft must be deck or raft"); break;
                    case "reference": cur.Reference = v; break;
                    case "donorseated": cur.DonorSeated = Bool(v, n, errors); break;
                    case "mirror": cur.Mirror = Bool(v, n, errors); break;
                    case "ship": cur.Ship = Bool(v, n, errors); break;
                    case "layout": cur.Layout = v.ToLowerInvariant(); if (Array.IndexOf(Layouts, cur.Layout) < 0) errors.Add($"line {n}: unknown layout {v}"); break;
                    case "role": cur.Role = v; break;
                    case "paint": cur.Paint = v; break;
                    case "facing": cur.Facing = v; break;
                    case "armpieces": cur.ArmPieces = v; break;
                    case "headlift":
                        if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out cur.HeadLift)) errors.Add($"line {n}: not a number: {v}");
                        break;
                    case "rig":
                        string r = v.ToLowerInvariant();
                        if (r == "standing") cur.Riggable = true; else if (r == "static") cur.Riggable = false; else errors.Add($"line {n}: Rig must be standing or static");
                        break;
                    case "standingheight":
                        if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out cur.StandingHeight)) errors.Add($"line {n}: not a number: {v}");
                        break;
                    default: errors.Add($"line {n}: unknown key {k}"); break;
                }
            }
            var seen = new HashSet<string>();
            foreach (var r in list)
            {
                if (!seen.Add(r.Id)) errors.Add($"[{r.Id}]: duplicate id");
                if (r.Source.Length == 0) errors.Add($"[{r.Id}]: no Source");
                if (r.Head != null && r.Graft == null) errors.Add($"[{r.Id}]: Head without Graft");
                if (r.Graft == "deck" && r.Reference == null) errors.Add($"[{r.Id}]: deck graft needs a Reference");
                if (r.Layout.Length == 0) errors.Add($"[{r.Id}]: no Layout");
                if (r.Paint.Length == 0) errors.Add($"[{r.Id}]: no Paint");
            }
            return list;
        }

        public static List<FigureRecipe> Load(string path, List<string> errors) => Parse(File.ReadAllText(path), errors);

        static bool Bool(string v, int n, List<string> errors)
        {
            switch (v.ToLowerInvariant()) { case "yes": case "true": case "1": return true; case "no": case "false": case "0": return false; }
            errors.Add($"line {n}: expected yes or no"); return false;
        }
    }
}
