using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunMotionSmokeAsync(List<object> checks)
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }

        static async Task WaitForAsync(Func<bool> ready, string message)
        {
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (!ready() && DateTime.UtcNow < deadline) await Task.Delay(20);
            Require(ready(), message);
        }

        static void RequireRestingVisual(FrameworkElement element)
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var translationStatus = visual.Properties.TryGetVector3("Translation", out var translation);
            Require(Math.Abs(visual.Opacity - element.Opacity) < .0001
                && Vector3.Distance(visual.Scale, Vector3.One) < .0001
                && translationStatus == CompositionGetValueStatus.Succeeded
                && Vector3.Distance(translation, Vector3.Zero) < .0001,
                "A stopped motion left its content transparent, scaled or translated.");
        }

        var originalSettings = _settings;
        var originalSettingsTab = _settingsTabIndex;
        var fixture = new Grid
        {
            Width = 18, Height = 18, Opacity = .63, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
        };
        Grid.SetRow(fixture, 1);
        try
        {
            CloseAuxiliaryPage();
            _notice.IsOpen = false;
            SaveDesktopPreferences(_settings with { Animations = true, AccessibilityMode = false, Theme = "light" });
            await NavigateAsync("frequency");
            _corpusOverview = null;
            ShowTableResults(new ResultColumn[] { new("Rank", 80), new("Word", 180), new("Frequency", 110) },
                Enumerable.Range(1, 205).Select(index => new ResultRow([index, "motion-" + index, (long)index])).ToArray());
            _query.Text = "motion preserved input";
            _resultList.SelectedIndex = 2;
            var query = _query;
            var rows = _allRows;
            var table = _resultList;
            var selection = table.SelectedItem;
            var body = _body.Children[0];
            var generation = _generation;
            for (var cycle = 0; cycle < 3; cycle++)
            {
                OpenAuxiliaryPage("settings");
                OpenAuxiliaryPage("glossary");
                CloseAuxiliaryPage();
            }
            Require(_auxiliaryKind is null && _body.Visibility == Visibility.Visible
                && ReferenceEquals(query, _query) && _query.Text == "motion preserved input"
                && ReferenceEquals(rows, _allRows) && ReferenceEquals(table, _resultList)
                && ReferenceEquals(selection, table.SelectedItem) && ReferenceEquals(body, _body.Children[0])
                && generation == _generation,
                "Rapid auxiliary-page transitions changed the workspace, input, result selection or task generation.");
            Require(_body.ChildrenTransitions is null && table.ItemContainerTransitions is { Count: 0 },
                "Custom motion stacked with a page transition or per-row result transitions.");
            ChangeResultPage(1);
            Require(_pageIndex == 1 && ReferenceEquals(rows, _allRows) && ReferenceEquals(table, _resultList)
                && table.Items.Count == 5 && table.ItemContainerTransitions is { Count: 0 },
                "Result paging changed the result source or restored per-row animations.");
            checks.Add(new { route = "motion_auxiliary_workspace_preservation_and_single_result_transition", success = true });

            // These calls run before the previous page's animation completes.
            foreach (var route in new[] { "kwic", "ngram", "locator", "frequency" }) await NavigateAsync(route);
            Require(_route == "frequency" && _auxiliaryKind is null && _body.Visibility == Visibility.Visible
                && _body.Children.Count == 1 && _run.IsEnabled && _query.IsEnabled
                && _body.ChildrenTransitions is null,
                "Rapid navigation did not leave a usable final workspace.");
            await WaitForAsync(() => _motion.ActiveCount == 0, "Navigation motion did not finish within three seconds.");
            if (_motion.Enabled) RequireRestingVisual(_body);
            checks.Add(new { route = "motion_rapid_navigation_final_workspace", success = true });

            // Exercise the controller independently of the host's current reduced-motion preference.
            // A small non-interactive visual leaves the business content and its layout intact.
            _motion.SetEnabled(false);
            _motion.SetEnabled(true);
            _motion.Play(fixture, FluentMotionKind.Content);
            Require(!fixture.IsLoaded && _motion.ActiveCount == 1,
                "The detached visual did not exercise the pending-load animation path.");
            await WaitForAsync(() => _motion.ActiveCount == 0,
                "An animation on a detached visual retained a pending Loaded handler.");
            // Attaching to an already loaded panel can synchronously load its child.
            // An unattached parent makes the removed-before-Loaded scenario deterministic.
            var pendingParent = new Grid();
            pendingParent.Children.Add(fixture);
            _motion.Play(fixture, FluentMotionKind.Content);
            Require(!fixture.IsLoaded && _motion.ActiveCount == 1,
                "The before-layout visual did not exercise the pending-load animation path.");
            pendingParent.Children.Remove(fixture);
            await WaitForAsync(() => !fixture.IsLoaded && _motion.ActiveCount == 0,
                "Removing a visual before its first layout left a pending animation.");
            checks.Add(new { route = "motion_detached_and_removed_before_first_layout_cleanup", success = true });

            _page.Children.Add(fixture);
            _page.UpdateLayout();
            await WaitForAsync(() => fixture.IsLoaded, "The motion verification visual did not join the visual tree.");
            foreach (var kind in new[] { FluentMotionKind.Page, FluentMotionKind.DrillIn,
                FluentMotionKind.DrillOut, FluentMotionKind.Content, FluentMotionKind.Notice })
            {
                _motion.Play(fixture, kind);
                Require(_motion.ActiveCount == 1, "A loaded motion visual did not start a tracked animation.");
                await WaitForAsync(() => _motion.ActiveCount == 0, $"The {kind} animation did not complete.");
                RequireRestingVisual(fixture);
            }
            checks.Add(new { route = "motion_composition_completion_preserves_nonunit_opacity", success = true, opacity = fixture.Opacity });

            _motion.Play(fixture, FluentMotionKind.DrillIn);
            _motion.Play(fixture, FluentMotionKind.Content);
            _motion.Play(fixture, FluentMotionKind.DrillOut);
            Require(_motion.ActiveCount == 1, "Repeated motion stacked multiple runs for one visual.");
            _motion.SetEnabled(false);
            Require(!_motion.Enabled && _motion.ActiveCount == 0, "Disabling motion left a pending animation.");
            RequireRestingVisual(fixture);
            await Task.Delay(300);
            RequireRestingVisual(fixture);
            Require(_motion.ActiveCount == 0, "A superseded completion callback revived a stopped animation.");
            checks.Add(new { route = "motion_replacement_and_disable_restore_visual", success = true });

            _motion.SetEnabled(true);
            _motion.Play(fixture, FluentMotionKind.Content);
            Require(_motion.ActiveCount == 1, "The unload verification animation did not start.");
            _page.Children.Remove(fixture);
            _page.UpdateLayout();
            await WaitForAsync(() => !fixture.IsLoaded && _motion.ActiveCount == 0,
                "Unloading an animated visual did not clean up its animation.");
            RequireRestingVisual(fixture);
            checks.Add(new { route = "motion_unloaded_visual_cleanup", success = true });

            // Put the fixture back so changing a preference interrupts an actual mounted animation.
            _page.Children.Add(fixture);
            _page.UpdateLayout();
            await WaitForAsync(() => fixture.IsLoaded, "The preference verification visual did not reload.");
            _motion.Play(fixture, FluentMotionKind.DrillIn);
            SaveDesktopPreferences(_settings with { Animations = false });
            Require(!DesktopAnimationsEnabled && !_motion.Enabled && _motion.ActiveCount == 0,
                "The interface-animation preference did not immediately stop active motion.");
            RequireRestingVisual(fixture);
            SaveDesktopPreferences(_settings with { Animations = true, AccessibilityMode = true });
            Require(!DesktopAnimationsEnabled && !_motion.Enabled && _motion.ActiveCount == 0,
                "Accessibility mode did not suppress motion.");
            SaveDesktopPreferences(_settings with { AccessibilityMode = false, Theme = "contrast" });
            Require(!DesktopAnimationsEnabled && !_motion.Enabled && _motion.ActiveCount == 0,
                "High contrast did not suppress motion.");
            SaveDesktopPreferences(_settings with { Theme = "light", Animations = true, AccessibilityMode = false });
            Require(_motion.Enabled == DesktopAnimationsEnabled,
                "Re-enabling motion did not respect the current Windows animation preference.");
            checks.Add(new { route = "motion_live_preferences_accessibility_contrast_and_system_gate", success = true,
                systemAnimations = WindowsIntegration.SystemAnimationsEnabled });
        }
        finally
        {
            _motion.Stop(fixture);
            _page.Children.Remove(fixture);
            CloseAuxiliaryPage();
            _settingsTabIndex = originalSettingsTab;
            SaveDesktopPreferences(originalSettings);
        }
    }
}
