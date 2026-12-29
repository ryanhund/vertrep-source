using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace HelicopterLoading
{
    /// <summary>
    /// The unit reference table "Helicopter hover operations" (DESIGN.md §H; page layout in
    /// research/unit-page-layout.md). It sits on the Overview tab, in the mod's own slot just before
    /// the description: a ContentControl drawn with the game's UnitPageFactTable template, holding a
    /// MuseumFactTable built with the game's own builder, so it looks like Combat direction. The mod
    /// adds that one element and changes nothing the game draws.
    /// </summary>
    internal static class UnitReference
    {
        private const string SlotTag = "HelicopterLoading.UnitReference";

        /// <summary>Per open page: what was last shown, so a layout pass with nothing new costs one comparison.</summary>
        private sealed class PageState
        {
            public object Entry;
            public bool Done;
        }

        private static readonly ConditionalWeakTable<ObjectInformationView, PageState> _pages = new ConditionalWeakTable<ObjectInformationView, PageState>();
        private static readonly Dictionary<string, MuseumFactTable> _tables = new Dictionary<string, MuseumFactTable>(StringComparer.OrdinalIgnoreCase);
        private static bool _warned;

        /// <summary>Postfix on the ObjectInformationView constructor: watch this page's layout passes until it closes.</summary>
        public static void Attach(ObjectInformationView view)
        {
            if (view == null) return;
            Noesis.EventHandler onLayout = null;
            onLayout = (s, e) => Refresh(view);
            view.LayoutUpdated += onLayout;
            view.Unloaded += (s, e) => view.LayoutUpdated -= onLayout;
            view.Loaded += (s, e) => { view.LayoutUpdated -= onLayout; view.LayoutUpdated += onLayout; };
        }

        private static void Refresh(ObjectInformationView view)
        {
            try
            {
                if (!(view.DataContext is ObjectInformationViewModel vm)) return;
                MuseumEntry entry = vm.SelectedMuseumEntry;
                PageState st = _pages.GetOrCreateValue(view);
                // Nothing new since the last pass: one comparison, no tree search.
                if (st.Done && ReferenceEquals(st.Entry, entry)) return;
                StackPanel overview = FindOverview(view);
                if (overview == null) return;   // the unit template isn't built yet (or isn't a unit page); try next pass
                ContentControl slot = overview.Children.OfType<ContentControl>().FirstOrDefault(c => SlotTag.Equals(c.Tag as string));

                st.Entry = entry;
                st.Done = true;
                MuseumFactTable table = TableFor(entry);
                if (table == null)
                {
                    if (slot != null) overview.Children.Remove(slot);
                    return;
                }
                if (slot == null)
                {
                    int at = -1;
                    for (int i = 0; i < overview.Children.Count; i++)
                    {
                        if (overview.Children[i] is FormatBindableTextBlock) { at = i; break; }
                    }
                    if (at < 0)
                    {
                        WarnOnce("the description wasn't found on the unit page; the hover operations table is off");
                        return;
                    }
                    if (!(view.FindResource("UnitPageFactTable") is DataTemplate template))
                    {
                        WarnOnce("the UnitPageFactTable template wasn't found; the hover operations table is off");
                        return;
                    }
                    slot = new ContentControl { Tag = SlotTag, ContentTemplate = template, Margin = new Thickness(0f, 0f, 0f, 12f) };
                    overview.Children.Insert(at, slot);
                }
                slot.Content = table;
            }
            catch (Exception ex)
            {
                WarnOnce("unit reference table: " + ex.Message);
            }
        }

        /// <summary>The Overview tab's StackPanel: tab 0 of the page's TabControl (present even while another tab shows).</summary>
        private static StackPanel FindOverview(DependencyObject root)
        {
            TabControl tabs = FindFirst<TabControl>(root);
            if (tabs == null || tabs.Items.Count == 0) return null;
            return (tabs.Items[0] as TabItem)?.Content as StackPanel;
        }

        private static T FindFirst<T>(DependencyObject root) where T : class
        {
            if (root == null) return null;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T hit) return hit;
                T deeper = FindFirst<T>(child);
                if (deeper != null) return deeper;
            }
            return null;
        }

        private static void WarnOnce(string what)
        {
            if (_warned) return;
            _warned = true;
            Log.Warn(what);
        }

        // ---- The table ----------------------------------------------------------------------

        private static MuseumFactTable TableFor(MuseumEntry entry)
        {
            if (!(entry is MuseumObjectEntry e) || string.IsNullOrEmpty(e.IniRef)) return null;
            string folder = entry is MuseumAircraftEntry ? "aircraft"
                : entry is MuseumSurfaceEntry || entry is MuseumSubSurfaceEntry ? "vessels" : null;
            if (folder == null) return null;
            string key = folder + "/" + e.IniRef;
            if (_tables.TryGetValue(key, out MuseumFactTable t)) return t;
            t = folder == "aircraft" ? HelicopterTable(e.IniRef) : ShipTable(e.IniRef);
            _tables[key] = t;
            return t;
        }

        private static MuseumFactTable HelicopterTable(string ini)
        {
            HeloCaps c = Capabilities.HeloForReference(ini, IsHelicopter(ini));
            if (c == null || !(c.Hifr || c.Hoist)) return null;
            var facts = new List<MuseumDetailFact>
            {
                new MuseumDetailFact { Label = Text.Get("RefColRefueling"), Value = c.Hifr ? YesText() : NoText() },
                new MuseumDetailFact { Label = Text.Get("RefColPassengers"), Value = c.Hoist ? YesText() : NoText() },
            };
            if (!string.IsNullOrEmpty(c.ReferenceNote))
            {
                // A line in the mod's language section, or (for a modder's unit) the text itself.
                string note = Text.Get(c.ReferenceNote);
                facts.Add(new MuseumDetailFact { Label = Text.Get("RefColRestrictions"), Value = note });
            }
            return Build(facts);
        }

        private static MuseumFactTable ShipTable(string ini)
        {
            ShipCaps c = Capabilities.ShipForReference("vessels", ini);
            if (c == null || !(c.Hifr || c.Hoist)) return null;
            List<string> helicopters = HelicopterTypes()
                .Where(h => Capabilities.PairAllowed(c, Capabilities.HeloForReference(h, true), h, fuel: true)
                         || Capabilities.PairAllowed(c, Capabilities.HeloForReference(h, true), h, fuel: false))
                .Select(ShortName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (helicopters.Count == 0) return null;
            var facts = new List<MuseumDetailFact>
            {
                new MuseumDetailFact { Label = Text.Get("RefColRefueling"), Value = c.Hifr ? YesText() : NoText() },
                new MuseumDetailFact { Label = Text.Get("RefColPassengers"), Value = c.Hoist ? YesText() : NoText() },
                new MuseumDetailFact { Label = Text.Get("RefColHelicopters"), Value = string.Join(", ", helicopters) },
            };
            return Build(facts);
        }

        // The game's own Yes and No (MuseumFacts.Yes/No, internal: the same language lines).
        private static string YesText() => Singleton<LanguageResourceHandler>.Instance.getText("YesNo", "True");
        private static string NoText() => Singleton<LanguageResourceHandler>.Instance.getText("YesNo", "False");

        private static MuseumFactTable Build(List<MuseumDetailFact> facts) =>
            MuseumFactTable.Build(Text.Get("RefSection"), false, new (string, object, List<MuseumDetailFact>)[] { (null, null, facts) });

        private static List<string> _heloTypes;

        /// <summary>Is this aircraft type a helicopter (the game's own unit data)?</summary>
        private static bool IsHelicopter(string ini)
        {
            try
            {
                return Singleton<UnitMetadataProvider>.Instance.UnitData.TryGetValue(("aircraft", ini), out var v)
                    && v.Item2 != null && v.Item2._objectType == ObjectBase.ObjectType.Helicopter;
            }
            catch { return false; }
        }

        /// <summary>Every helicopter type the game knows that has the mod's section (fixed-wing aircraft have none).</summary>
        private static List<string> HelicopterTypes()
        {
            if (_heloTypes != null) return _heloTypes;
            var list = new List<string>();
            foreach ((string folder, string name) in Singleton<UnitMetadataProvider>.Instance.UnitData.Keys)
            {
                if (folder == "aircraft" && IsHelicopter(name) && Capabilities.HeloForReference(name, true) != null) list.Add(name);
            }
            _heloTypes = list;
            return list;
        }

        /// <summary>The game's short name: the second part of the Default line in aircraft_names ("SH-3H,SH-3H").</summary>
        private static string ShortName(string ini)
        {
            try
            {
                IniHandler names = LocalizationLoader.OpenVirtualLocalizationFile(
                    "language_" + Singleton<LanguageResourceHandler>.Instance.Language, "aircraft_names", "aircraft_names");
                string line = names?.readValue(ini, "Default", "", false) ?? "";
                string[] parts = line.Split(',');
                if (parts.Length > 1 && parts[1].Trim().Length > 0) return parts[1].Trim();
                if (parts[0].Trim().Length > 0) return parts[0].Trim();
            }
            catch { }
            return ini;
        }
    }
}
