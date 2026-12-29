// Every tuned number in the figure library, as a fraction of a figure's height (or a triangle count).
// The offline prototype (tools/figure-proto, 19-20 Nov 2026) worked in raw mesh units on figures
// about 0.026 units tall; each value below is that number divided by 0.026 unless noted.
namespace HelicopterLoading.Figures
{
    public static class FigureFractions
    {
        // ---- Splitting (pieces_lib.py) ----
        /// <summary>Weld tolerance. The prototype welded exactly; 1e-7 units (about 4e-6 of the height) was enough to join civ_sailor_a's hands. 1e-4 leaves a wide margin and is still far below any modeled gap.</summary>
        public const float WeldTolerance = 1e-4f;
        /// <summary>Touch distance: 0.0008 units / 0.026 (pieces_lib.py `touch`).</summary>
        public const float TouchDistance = 0.0008f / 0.026f;
        /// <summary>A component with at least this many triangles is a body (pieces_lib.py).</summary>
        public const int BodyMinTriangles = 250;
        /// <summary>Partial bodies merge only while each has fewer triangles than this (pieces_lib.py).</summary>
        public const int PartialBodyMaxTriangles = 600;
        /// <summary>... and their total stays at or under this (pieces_lib.py).</summary>
        public const int MergedBodyMaxTriangles = 700;

        // ---- Head grafts (deckhead.py, graft.py) ----
        /// <summary>Where the receiving figure's head is cut off: 0.0047 units below the top (deckhead.py CUT, graft.py RCUT).</summary>
        public const float HeadCut = 0.0047f / 0.026f;
        /// <summary>How far down the donor head is taken, so its neck reaches into the collar: 0.0056 units (DESIGN.md "about 21%"; deckhead.py DSEL).</summary>
        public const float DonorHeadDepth = 0.0056f / 0.026f;
        /// <summary>Band just above the cut whose points give the neck's center: 0.0006 units (deckhead.py head_info).</summary>
        public const float NeckBand = 0.0006f / 0.026f;
        /// <summary>
        /// The one-man raft body is seated (0.0124 units tall where a standing figure is 0.026), so its cut is
        /// a fraction of its own height: 0.0047 / 0.0124 (graft.py RCUT on one_man_raft_pilot_us).
        /// </summary>
        public const float SeatedHeadCut = 0.0047f / 0.0124f;
        /// <summary>The game's character meshes are drawn with a standing person this tall (units); seated meshes share that scale.</summary>
        public const float GameStandingHeight = 0.026f;
        /// <summary>Below its cut a donor keeps only the neck column within this radius of the neck point (21 Nov, from the graft renders).</summary>
        public const float NeckRadius = 0.045f;
        /// <summary>Just above the cut (FlapBand) a donor keeps only what lies within FlapRadius of the neck: drops raised collars and hoods behind the neck (21 Nov).</summary>
        public const float FlapBand = 0.04f, FlapRadius = 0.06f;
        /// <summary>The neck waist is searched between these depths below the top, as fractions of a standing height (21 Nov, from slices of 13 figures: waists at 0.12-0.17).</summary>
        public const float NeckSearchTop = 0.10f, NeckSearchBottom = 0.20f;
        /// <summary>A donor head is taken down to this far below its neck waist (then only the neck column), so its own neck skin reaches the receiver's collar and the extruded part stays inside the torso (21 Nov: 0.035 left a long streaked extrusion showing).</summary>
        public const float NeckBelowWaist = 0.06f;
        /// <summary>Edges of the head's bottom loop within this height of its lowest point are the neck's rim (extruded); the rest is a slit, closed (21 Nov).</summary>
        public const float NeckRimBand = 0.07f;
        /// <summary>The new head sits this much lower than the receiver's neck waist: the necks read too long in game at 0 (21 Nov).</summary>
        public const float HeadSink = 0.02f;
        /// <summary>The donor head's open bottom edge is extruded down along the neck until it is this far below the receiver's cut, so no gap shows from above (21 Nov).</summary>
        public const float NeckExtrude = 0.05f;
        /// <summary>Donor head parts (head, cap, hair) are centered within this distance of the neck, sideways; anything further (a raised hand) is left behind. New in the library, set from the assault-raft donors.</summary>
        public const float HeadPartRadius = 0.08f;

        // ---- Facing (DESIGN.md "Which way the figure faces"; graft.py forward()) ----
        /// <summary>
        /// The shoulder line is the main horizontal direction of cross-sections between these heights. DESIGN.md says
        /// 60-80%; 70-80% is used because hands behind the back or binoculars held at 60-70% turned the axis by
        /// 90 degrees on about ten ship-crew figures (allframes render, 20 Nov).
        /// </summary>
        public const float ShoulderBandLow = 0.70f, ShoulderBandHigh = 0.80f;
        /// <summary>Points below this height are the feet (graft.py forward(): 0.06 of the height).</summary>
        public const float FeetBand = 0.06f;
        /// <summary>The feet are compared with the shins in this band to tell forward from back (chosen from renders of nine figures, 20 Nov).</summary>
        public const float ShinBandLow = 0.10f, ShinBandHigh = 0.20f;

        // ---- Scalp repaint (hair.py) ----
        /// <summary>The head for the scalp mask: triangles wholly above 0.0040 units below the top (hair.py).</summary>
        public const float ScalpHead = 0.0040f / 0.026f;
        /// <summary>Front of the head: scalp above this drop from the top (hair.py `brow` argument; chosen from renders, see README).</summary>
        public const float ScalpBrow = 0.0012f / 0.026f;
        /// <summary>Back of the head: scalp above this drop from the top (hair.py `back` argument; chosen from renders, see README).</summary>
        public const float ScalpBack = 0.0030f / 0.026f;

        // ---- Rigging ----
        /// <summary>Only figures at least this fraction of the tallest figure in their mesh are rigged (kneeling and crouched figures are refused).</summary>
        public const float RigMinHeight = 0.90f;
    }
}
