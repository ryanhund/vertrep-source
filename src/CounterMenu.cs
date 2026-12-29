using System;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace HelicopterLoading
{
    /// <summary>
    /// The "how many" menu entry (DESIGN.md §B, chosen 19 Nov from the mockups): one row of the
    /// game's flat buttons, [−] 1 of 8 [+] [All] [Confirm], under a centered, greyed heading with
    /// the detachment's name when there's only one detachment.
    ///
    /// How it gets into the game's menu: a menu entry's Label can be any object, and the menu
    /// shows a ready-made UI element as it is. So the mod builds the row from its own layout text
    /// (GUI.ParseXaml, as the game does for campaign screens) and puts the element in the Label.
    /// No new layout type is registered. Everything the row does is set from code here, not by
    /// data binding. If the layout can't be built, Menus falls back to the game's own slider.
    /// </summary>
    internal static class CounterMenu
    {
        private static bool? _works;   // null: not tried yet

        /// <summary>
        /// A bare frame for the counter's own menu entry: just its content, with none of the
        /// game's menu-entry look (the icon and arrow columns, the padding, the hover
        /// highlight). Test 4: in the game's frame the row was inset on both sides, and on hover
        /// the whole entry lit up in a grey that hid the buttons' own grey.
        /// </summary>
        private const string BareFrame = @"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='MenuItem'>
  <ContentPresenter ContentSource='Header'/>
</ControlTemplate>";
        private static ControlTemplate _bare;
        private static bool _bareFailed;

        // Colors from the game's Style.ButtonBase (globalgamemanagers.assets), via the mockup.
        private const string Xaml = @"
<StackPanel xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
            xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
            Background='Transparent' Margin='0,6,0,6'>
  <StackPanel.Resources>
    <Style x:Key='HLFlat' TargetType='Button'>
      <Setter Property='Background' Value='#393D40'/>
      <Setter Property='Foreground' Value='#949AA1'/>
      <Setter Property='FontSize' Value='13'/>
      <Setter Property='Padding' Value='10,7,10,7'/>
      <Setter Property='Focusable' Value='False'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='Bd' Property='Background' Value='#C04A3C'/>
                <Setter Property='Foreground' Value='#D7D7D7'/>
              </Trigger>
              <Trigger Property='IsEnabled' Value='False'>
                <Setter TargetName='Bd' Property='Background' Value='#242629'/>
                <Setter Property='Foreground' Value='#3F4147'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </StackPanel.Resources>
  <TextBlock x:Name='Heading' HorizontalAlignment='Center' FontSize='13' Foreground='#6C7075' Margin='6,0,6,6'/>
  <StackPanel x:Name='Row' Orientation='Horizontal' HorizontalAlignment='Left' Margin='6,0,6,0'>
    <Button x:Name='Minus' Style='{StaticResource HLFlat}' Width='27' Padding='0,7,0,7' Content='−'/>
    <Grid Margin='6,0,6,0' VerticalAlignment='Center'>
      <TextBlock x:Name='Widest' FontSize='13' Visibility='Hidden'/>
      <TextBlock x:Name='Number' FontSize='13' Foreground='#D7D9DB' HorizontalAlignment='Center'/>
    </Grid>
    <Button x:Name='Plus' Style='{StaticResource HLFlat}' Width='27' Padding='0,7,0,7' Content='+'/>
    <Button x:Name='All' Style='{StaticResource HLFlat}' Margin='6,0,0,0'/>
    <Button x:Name='Confirm' Style='{StaticResource HLFlat}' Margin='6,0,0,0'/>
  </StackPanel>
</StackPanel>";

        /// <summary>
        /// The menu entry, or null if the layout can't be built in this game version (the caller
        /// then uses the slider). <paramref name="heading"/> is the detachment's name when it's the
        /// only one, else null.
        /// </summary>
        public static ContextMenuItem Build(GroundCargoManifestEntry g, int seats, string heading, Action<GroundCargoManifestEntry, int> choose, ObjectBase helo = null)
        {
            if (_works == false) return null;
            int max = Math.Min(g.Personnel, seats);
            if (max <= 0) return null;
            try
            {
                var root = GUI.ParseXaml(Xaml) as FrameworkElement;
                if (root == null) throw new InvalidOperationException("the layout parsed to nothing");
                var head = (TextBlock)root.FindName("Heading");
                var row = (FrameworkElement)root.FindName("Row");
                var minus = (Button)root.FindName("Minus");
                var plus = (Button)root.FindName("Plus");
                var number = (TextBlock)root.FindName("Number");
                var widest = (TextBlock)root.FindName("Widest");
                var all = (Button)root.FindName("All");
                var confirm = (Button)root.FindName("Confirm");

                if (heading != null) head.Text = heading;
                else head.Visibility = Visibility.Collapsed;

                int value = 1;
                // "x of y": y is the detachment's size, even when the free seats stop the counter
                // lower (user, 19 Nov: y = the larger of the two).
                int of = Math.Max(g.Personnel, max);
                string Show(int n) => Text.Format("CountOf", "n", n, "max", of);
                widest.Text = Show(of);   // reserve the widest value's width, so the buttons don't move
                // When the free seats stop the count short of the whole detachment, say so on
                // Max and on + once it greys out at the limit (user, 19 Nov).
                bool limited = g.Personnel > seats;
                if (limited)
                {
                    // Tooltips on a greyed-out button show only with this set; if it fails, only that tooltip is lost.
                    try { ToolTipService.SetShowOnDisabled(plus, true); }
                    catch (Exception ex) { Log.Warn("counter menu: tooltip on the greyed + unavailable: " + ex.Message); }
                }
                // {n}: free seats; {n_current}/{n_max}: people aboard now and the helicopter's capacity.
                int aboard = helo != null ? helo._obp.CurrentTransportedOnBoard.Value : 0;
                int capacity = helo != null ? helo._obp._transportCapacity : 0;
                string seatsTip = limited ? Text.Format("TipSeatsFull", "n", seats, "n_current", aboard, "n_max", capacity) : null;
                void Refresh()
                {
                    number.Text = Show(value);
                    minus.IsEnabled = value > 1;
                    plus.IsEnabled = value < max;
                    plus.ToolTip = limited && value >= max ? seatsTip : null;
                }
                Refresh();

                all.Content = limited ? Text.Format("CountMax", "n", max) : Text.Get("CountAll");   // {n} filled only if the text still has it
                if (limited) all.ToolTip = seatsTip;
                confirm.Content = Text.Get("Confirm");

                minus.Click += (s, e) => { if (value > 1) { value--; Refresh(); } };
                plus.Click += (s, e) => { if (value < max) { value++; Refresh(); } };
                all.Click += (s, e) => { CloseMenu(); choose(g, limited ? max : 0); };
                confirm.Click += (s, e) => { CloseMenu(); choose(g, value); };

                // Clicks between the buttons mustn't reach the menu entry (it would close the menu).
                root.MouseLeftButtonDown += (s, e) => e.Handled = true;
                root.MouseLeftButtonUp += (s, e) => e.Handled = true;

                // Once shown: give the menu entry around the row the bare frame (once).
                bool framed = false, sized = false;
                root.Loaded += (s, e) =>
                {
                    if (framed) return;
                    framed = true;
                    StripMenuItemFrame(root);
                };

                // With a heading wider than the row, All and Confirm grow by equal extra padding
                // (not equal width), so each keeps the same space around its text.
                if (heading != null)
                {
                    root.Loaded += (s, e) =>
                    {
                        if (sized) return;
                        sized = true;
                        try
                        {
                            var inf = new Size(float.PositiveInfinity, float.PositiveInfinity);
                            head.Measure(inf);
                            row.Measure(inf);
                            float extra = (head.DesiredSize.Width - row.DesiredSize.Width) / 4f;
                            if (extra <= 0f) return;
                            all.Padding = new Thickness(10f + extra, 7f, 10f + extra, 7f);
                            confirm.Padding = new Thickness(10f + extra, 7f, 10f + extra, 7f);
                        }
                        catch (Exception ex) { Log.Warn("counter menu sizing: " + ex.Message); }
                    };
                }

                _works = true;
                return new ContextMenuItem { Label = root };
            }
            catch (Exception ex)
            {
                _works = false;
                Log.Warn("the counter menu couldn't be built, so the game's slider is used instead: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Finds the menu entry (MenuItem) the row sits in and swaps its template for the bare
        /// frame. Only that one entry changes; the rest of the menu keeps the game's look.
        /// </summary>
        private static void StripMenuItemFrame(FrameworkElement row)
        {
            if (_bareFailed) return;
            try
            {
                DependencyObject d = row;
                while (d != null && !(d is MenuItem)) d = VisualTreeHelper.GetParent(d);
                if (!(d is MenuItem item)) { Log.Warn("counter menu: no menu entry found around the row"); return; }
                if (_bare == null) _bare = (ControlTemplate)GUI.ParseXaml(BareFrame);
                item.Template = _bare;
            }
            catch (Exception ex)
            {
                _bareFailed = true;
                Log.Warn("counter menu: couldn't strip the menu entry's frame, so it keeps the game's look: " + ex.Message);
            }
        }

        /// <summary>Closes the game's right-click menu, as it does itself (MainGameView.ContextMenuCanvas).</summary>
        private static void CloseMenu()
        {
            try { MainGameView.Instance.ContextMenuCanvas.ContextMenu.IsOpen = false; }
            catch (Exception ex) { Log.Warn("closing the menu: " + ex.Message); }
        }
    }
}
