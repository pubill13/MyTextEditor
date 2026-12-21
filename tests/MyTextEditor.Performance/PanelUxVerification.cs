using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MyTextEditor;
using MyTextEditor.Models;
using MyTextEditor.Services;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;

internal static class PanelUxVerification
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, Private)!.GetValue(target)!;
    private static void Set(object target, string name, object? value) => target.GetType().GetField(name, Private)!.SetValue(target, value);
    private static object? Call(object target, string name, params object?[] args) => target.GetType().GetMethod(name, Private)!.Invoke(target, args);
    private static void Check([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    public static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(ThemePalette.Get("Light").CreateResources());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OmniEdit;component/Themes/Controls.xaml", UriKind.Relative) });
        var window = new MainWindow { ShowInTaskbar = false, WindowState = WindowState.Normal, Width = 1380, Height = 860 };
        // Keep the real user's settings and documents untouched, including the closing flush.
        Set(window, "_settingsReady", false);
        Field<DispatcherTimer>(window, "_settingsSaveTimer").Stop();
        try
        {
            window.Show(); window.Activate(); Pump();
            VerifySettings();
            VerifyInputs(window);
            VerifyPanel(window);
            VerifyEscape(window);
            Console.WriteLine("PASS panel resize, visibility and Escape focus");
            VerifyToolbar(window);
            VerifyFavorites(window);
            VerifyLayout(window);
            Console.WriteLine("PASS panel visibility/width, search replacement/focus arbitration, Esc routing, settings JSON and five-theme layouts");
            Console.WriteLine($"Actual WPF DPI: {VisualTreeHelper.GetDpi(window).PixelsPerInchX:0}; physical Korean IME composition and other OS DPI settings were not automated.");
            return 0;
        }
        finally
        {
            Field<DispatcherTimer>(window, "_settingsSaveTimer").Stop(); window.Hide();
            foreach (var document in window.Documents) document.Editor.ReleaseResources();
            Set(window, "_allowClose", true); window.Close(); app.Shutdown();
        }
    }

    private static void VerifyInputs(MainWindow window)
    {
        var settings = Field<UserSettings>(window, "_settings");
        var all = Field<TextBox>(window, "SimpleAllBox");
        var any = Field<TextBox>(window, "SimpleAnyBox");
        var exclude = Field<TextBox>(window, "SimpleExcludeBox");
        var conditionMode = Field<CheckBox>(window, "UseConditionSearchCheck");
        conditionMode.IsChecked = true;
        var boxes = new[] { all, any, exclude };
        Call(window, "SetToolsVisible", true, false);
        Field<System.Windows.Controls.TabControl>(window, "ToolTabs").SelectedIndex = 0;
        all.Clear(); any.Clear(); exclude.Clear();
        var summary = Field<Border>(window, "ConditionSummaryBorder");
        Check(summary.Visibility == Visibility.Collapsed, "Empty condition summary still reserves space");
        var resultOptions = Field<Expander>(window, "SearchResultOptionsExpander");
        var context = Field<ComboBox>(window, "ContextLinesCombo");
        Check(!resultOptions.IsExpanded, "Result display options should initially be folded");
        context.SelectedIndex = 3;
        resultOptions.IsExpanded = true; Pump();
        resultOptions.IsExpanded = false; Pump();
        Check(((ComboBoxItem)context.SelectedItem).Content.ToString() == "3", "Folding display options reset the saved context count");
        Check(resultOptions.Header.ToString()!.Contains("3줄"), "Folded options hide the active context size");
        var searchOptions = Call(window, "CurrentSearchOptions") as MyTextEditor.Core.Models.SearchOptions;
        Check(searchOptions?.ContextLines == 3, "Folded display option no longer reaches search");
        all.Text = "AAA, 한글"; any.Text = "BBB"; exclude.Text = "CC";
        Check(summary.Visibility == Visibility.Visible && Field<TextBlock>(window, "ConditionSummaryText").Text.Contains("AAA"), "Nonempty condition summary missing");
        foreach (var (box, name) in boxes.Zip(new[] { "All", "Any", "Exclude" }))
        {
            box.BringIntoView(); box.Focus(); box.Select(1, 0); Pump();
            Check(settings.LastSearchField == name, $"Search field focus not tracked: {name}");
            Check(box.SelectionLength == 0, "Ordinary focus unexpectedly selects all");
            var previous = boxes.Select(item => item.Text).ToArray();
            for (int count = 0; count < 3; count++) Call(window, "ShowSearchInput");
            Pump();
            Check(box.IsKeyboardFocused && box.SelectedText == box.Text, $"Repeated Find did not select the active {name} input");
            box.SelectedText = "새 검색😀";
            Check(box.Text == "새 검색😀", "New search text accumulated instead of replacing the selection");
            for (int index = 0; index < boxes.Length; index++)
                if (boxes[index] != box) Check(boxes[index].Text == previous[index], "Find changed an unrelated search condition");
        }
        var from = Field<TextBox>(window, "ReplaceFromBox");
        var to = Field<TextBox>(window, "ReplaceToBox");
        from.Text = "기존 찾기"; to.Text = "유지할 치환";
        Call(window, "ShowSearchInput"); Call(window, "ShowReplaceInput"); Pump();
        Check(from.IsKeyboardFocused && from.SelectedText == from.Text, "Latest Ctrl+H request lost focus to an older Find request");
        Check(to.Text == "유지할 치환", "Replace focus cleared the replacement input");
        Call(window, "ShowReplaceInput"); Call(window, "ShowSearchInput"); Pump();
        Check(exclude.IsKeyboardFocused && exclude.SelectedText == exclude.Text, "Latest Find request lost to Replace");
        conditionMode.IsChecked = false;
        var literal = Field<TextBox>(window, "LiteralFindBox");
        var clear = Field<Button>(window, "ClearLiteralFindButton");
        Check(AutomationProperties.GetName(literal) == "찾을 텍스트" && AutomationProperties.GetName(clear) == "검색어 지우기" &&
            boxes.All(box => !string.IsNullOrWhiteSpace(AutomationProperties.GetName(box))), "Search fields and clear button need accessible names");
        literal.Clear();
        Check(summary.Visibility == Visibility.Collapsed, "Empty literal search still displays an instruction box");
        literal.Text = "기존 단어";
        Check(summary.Visibility == Visibility.Visible, "Literal search summary missing");
        Call(window, "ShowSearchInput"); Pump();
        Check(literal.IsKeyboardFocused && literal.SelectedText == literal.Text,
            "Ordinary Find did not select the current literal query");
        Check(clear.IsVisible, "Nonempty literal search has no clear action");
        var conditions = boxes.Select(box => box.Text).ToArray();
        clear.Focus();
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        Check(literal.IsKeyboardFocused && literal.Text == "" && !clear.IsVisible &&
            boxes.Select(box => box.Text).SequenceEqual(conditions), "Clear should affect only the query and return focus");
        literal.Text = "기존 단어";
        conditionMode.IsChecked = true;
        Check(clear.Visibility == Visibility.Collapsed && literal.Text == "기존 단어", "Inactive query should be preserved with clear hidden");
        Field<CheckBox>(window, "MatchCaseCheck").IsChecked = true;
        Field<CheckBox>(window, "WholeWordCheck").IsChecked = true;
        Field<ComboBox>(window, "ContextLinesCombo").SelectedIndex = 2;
        string history = JsonSerializer.Serialize(settings.RecentSearches);
        Call(window, "ResetConditions_Click", window, new RoutedEventArgs()); Pump();
        Check(boxes.All(box => box.Text.Length == 0), "Condition reset left search inputs behind");
        Check(Field<CheckBox>(window, "MatchCaseCheck").IsChecked == true && Field<CheckBox>(window, "WholeWordCheck").IsChecked == true && Field<ComboBox>(window, "ContextLinesCombo").SelectedIndex == 2, "Condition reset changed search options");
        Check(JsonSerializer.Serialize(settings.RecentSearches) == history, "Condition reset changed recent history");
        Console.WriteLine("PASS repeated Find selects all, replacement is non-accumulating, ordinary focus unchanged, latest focus request wins");
    }

    private static void VerifyPanel(MainWindow window)
    {
        var settings = Field<UserSettings>(window, "_settings");
        var panel = Field<FrameworkElement>(window, "ToolPanel");
        var column = Field<ColumnDefinition>(window, "ToolColumn");
        var tabs = Field<System.Windows.Controls.TabControl>(window, "ToolTabs");
        var documents = Field<System.Windows.Controls.TabControl>(window, "DocumentTabs");
        var menu = Field<MenuItem>(window, "ToolsMenuItem");
        var toggle = Field<ToggleButton>(window, "ToolsToggleButton");
        Call(window, "SetToolsVisible", true, false);
        column.Width = new GridLength(417); window.UpdateLayout(); Pump();
        double width = column.ActualWidth, editorWidth = documents.ActualWidth;
        tabs.SelectedIndex = 1; Pump();
        var from = Field<TextBox>(window, "ReplaceFromBox");
        var scroll = Ancestor<ScrollViewer>(from)!;
        scroll.ScrollToVerticalOffset(135); Pump();
        double offset = scroll.VerticalOffset;
        string input = from.Text, history = JsonSerializer.Serialize(settings.RecentSearches);
        Call(window, "SetToolsVisible", false, false); window.UpdateLayout(); Pump();
        Check(panel.Visibility == Visibility.Collapsed && !menu.IsChecked && toggle.IsChecked == false, "Hide/menu/toggle state is inconsistent");
        Check(Field<ColumnDefinition>(window, "ToolSplitterColumn").ActualWidth == 0 && column.ActualWidth == 0, "Hidden panel still occupies columns");
        Check(documents.ActualWidth > editorWidth + 400, "Editor did not expand into hidden panel space");
        Check(Math.Abs(settings.ToolPanelWidth - width) < 1, "Panel width was not captured before hiding");
        Call(window, "SetToolsVisible", true, false); window.UpdateLayout(); Pump();
        Check(panel.Visibility == Visibility.Visible && menu.IsChecked && toggle.IsChecked == true && Math.Abs(column.ActualWidth - width) < 1, "Show did not restore width/menu/toggle state");
        Check(tabs.SelectedIndex == 1 && Math.Abs(scroll.VerticalOffset - offset) < 1 && from.Text == input, "Hide/show lost tool tab/input/scroll");
        Check(JsonSerializer.Serialize(settings.RecentSearches) == history, "Hide/show changed recent history");
        Call(window, "ShowSearchInput"); Pump();
        Check(Math.Abs(column.ActualWidth - width) < 1, "Find on visible panel reset its width");
        Check(settings.SelectedToolTab == 0, "Selected tool tab not tracked");
        menu.IsChecked = false; Call(window, "ToggleTools_Click", menu, new RoutedEventArgs()); Pump();
        Check(panel.Visibility == Visibility.Collapsed, "View menu does not use panel hide path");
        Call(window, "ShowReplaceInput"); Pump();
        Check(panel.Visibility == Visibility.Visible && settings.SelectedToolTab == 1, "Replace did not restore tool tab");
    }

    private static void VerifyEscape(MainWindow window)
    {
        var panel = Field<FrameworkElement>(window, "ToolPanel");
        Call(window, "ShowSearchInput"); Pump();
        var combo = Field<ComboBox>(window, "ContextLinesCombo");
        combo.Focus(); combo.IsDropDownOpen = true; Pump();
        RaiseEscape(combo, window); Pump();
        Check(panel.Visibility == Visibility.Visible, "Escape from open combo hid the whole panel");
        combo.IsDropDownOpen = false;
        var input = Field<TextBox>(window, "SimpleAllBox");
        input.Focus(); Pump(); RaiseEscape(input, window); Pump();
        Check(panel.Visibility == Visibility.Collapsed, "Escape inside panel did not hide it");
        Check(window.Documents[0].Editor.IsEditorFocused, "Escape did not restore editor focus");
        Call(window, "SetToolsVisible", true, false); Pump();
        window.Documents[0].Editor.FocusEditor(); Pump();
        RaiseEscape(window, window); Pump();
        Check(panel.Visibility == Visibility.Visible, "Escape outside panel hid it");
    }

    private static void VerifyLayout(MainWindow window)
    {
        Call(window, "ShowSearchInput"); Pump();
        var search = Field<Button>(window, "SearchButton");
        var scroll = Ancestor<ScrollViewer>(Field<TextBox>(window, "SimpleAllBox"))!;
        Check(Ancestor<ScrollViewer>(search) is null, "Find command is still inside scrolling content");
        foreach (var palette in ThemePalette.All)
        {
            Call(window, "ApplyTheme", palette.Id);
            foreach (double width in new[] { 1040d, 1920d })
            {
                window.Width = width; window.Height = 720; window.UpdateLayout(); Pump();
                Field<ColumnDefinition>(window, "ToolColumn").Width = new GridLength(280);
                Field<CheckBox>(window, "UseConditionSearchCheck").IsChecked = false;
                Field<TextBox>(window, "LiteralFindBox").Text = "요청 처리 완료";
                scroll.ScrollToTop(); window.UpdateLayout(); Pump();
                var clear = Field<Button>(window, "ClearLiteralFindButton");
                var keyHint = Field<TextBlock>(window, "FindKeyHint");
                Check(clear.IsVisible && keyHint.IsVisible && keyHint.ActualWidth >= keyHint.DesiredSize.Width - 1,
                    $"Find clear action or keyboard hint clipped at minimum panel width: {palette.Id}");
                Check(Contrast(search) >= 4.5, $"Primary action text is difficult to read: {palette.Id}");
                var caption = Descendants<TextBlock>(search).Single();
                Check(((SolidColorBrush)caption.Foreground).Color == ((SolidColorBrush)search.Foreground).Color,
                    $"Primary action caption lost its contrast: {palette.Id}");
                var edit = Field<Button>(window, "FavoriteOverflowButton");
                var host = Field<Grid>(window, "FavoriteToolbarHost");
                Check(edit.TranslatePoint(new Point(), host).X + edit.ActualWidth <= host.ActualWidth + 1,
                    $"Favorites menu clipped at {width}/{palette.Id}");
                if (width == 1040) Capture(window, palette.Id + "-find");
                Field<CheckBox>(window, "UseConditionSearchCheck").IsChecked = true;
                window.UpdateLayout(); Pump();
                foreach (var hint in new[] { Field<TextBlock>(window, "ConditionInputHint"), Field<TextBlock>(window, "ConditionInputExample") })
                {
                    var text = new FormattedText(hint.Text, System.Globalization.CultureInfo.CurrentUICulture,
                        hint.FlowDirection, new Typeface(hint.FontFamily, hint.FontStyle, hint.FontWeight, hint.FontStretch),
                        hint.FontSize, hint.Foreground, VisualTreeHelper.GetDpi(hint).PixelsPerDip);
                    Check(hint.ActualWidth >= text.WidthIncludingTrailingWhitespace && hint.ActualHeight < text.Height * 1.5,
                        $"Condition hint clipped or wrapped at minimum panel width: {hint.Text}/{palette.Id}");
                }
                Point before = search.TranslatePoint(new Point(), window);
                scroll.ScrollToBottom(); Pump();
                Check(Math.Abs(search.TranslatePoint(new Point(), window).Y - before.Y) < 1, "Search button moved when scrolling");
                foreach (var button in Descendants<ButtonBase>(window).Where(button => button.IsVisible && button.Content is string label && new[] { "새 문서", "열기", "저장", "실행 취소", "다시 실행", "찾기" }.Contains(label)))
                {
                    Point position = button.TranslatePoint(new Point(), window);
                    Check(position.X >= -1 && position.Y >= -1 && position.X + button.ActualWidth <= window.ActualWidth + 1 && position.Y + button.ActualHeight <= window.ActualHeight + 1, $"Primary command clipped: {button.Content} at {width}/{palette.Id}");
                }
                if (width == 1040)
                {
                    scroll.ScrollToTop(); Pump();
                    Capture(window, palette.Id);
                    Field<Expander>(window, "SearchResultOptionsExpander").IsExpanded = true;
                    scroll.ScrollToBottom(); Pump();
                    Capture(window, palette.Id + "-options");
                    Field<Expander>(window, "SearchResultOptionsExpander").IsExpanded = false;
                    Field<System.Windows.Controls.TabControl>(window, "ToolTabs").SelectedIndex = 1; Pump();
                    Capture(window, palette.Id + "-tools");
                    Field<ScrollViewer>(window, "TransformScrollViewer").ScrollToBottom(); Pump();
                    Capture(window, palette.Id + "-tools-bottom");
                    Field<System.Windows.Controls.TabControl>(window, "ToolTabs").SelectedIndex = 0; Pump();
                    Call(window, "DetachTools_Click", window, new RoutedEventArgs()); Pump();
                    var detached = Field<Window>(window, "_toolsWindow");
                    detached.Width = detached.MinWidth;
                    detached.Height = 700;
                    scroll.ScrollToTop(); detached.UpdateLayout(); Pump();
                    var hint = Field<TextBlock>(window, "ConditionInputHint");
                    Check(hint.IsVisible && hint.ActualWidth >= 210, "Detached condition hint is clipped");
                    Capture(detached, palette.Id + "-detached");
                    Call(window, "DetachTools_Click", window, new RoutedEventArgs()); Pump();
                }
            }
        }
        Console.WriteLine("PASS fixed Find command and primary button bounds at 1040/1920 logical pixels, all five palettes");
    }

    private static double Contrast(Button button)
    {
        static double Luminance(System.Windows.Media.Brush brush)
        {
            var color = ((SolidColorBrush)brush).Color;
            return 0.2126 * color.ScR + 0.7152 * color.ScG + 0.0722 * color.ScB;
        }
        var foreground = Luminance(button.Foreground);
        var background = Luminance(button.Background);
        return (Math.Max(foreground, background) + 0.05) / (Math.Min(foreground, background) + 0.05);
    }

    private static void VerifyToolbar(MainWindow window)
    {
        var bar = Field<Grid>(window, "MainToolbarGrid");
        var menu = Field<System.Windows.Controls.Menu>(window, "MainMenu");
        var status = Field<ToggleButton>(window, "SyncFilesMenuItem");
        var fileCommand = Field<MenuItem>(window, "MonitorFileMenuItem");
        var settings = Field<UserSettings>(window, "_settings");
        var documentArea = Field<Grid>(window, "MainContentGrid");
        Check(bar.IsAncestorOf(menu) && !bar.IsAncestorOf(status), "Menu must share the toolbar and monitoring must stay in the status area");
        fileCommand.IsChecked = !fileCommand.IsChecked;
        fileCommand.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(settings.AutoReloadFiles == fileCommand.IsChecked && status.IsChecked == fileCommand.IsChecked,
            "File menu did not synchronize monitoring with the status bar");
        status.IsChecked = !status.IsChecked;
        status.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(status.IsChecked == fileCommand.IsChecked && status.IsChecked == settings.AutoReloadFiles,
            "Status bar did not synchronize monitoring with the file menu");
        var message = Field<TextBlock>(window, "StatusMessage");
        var original = message.Text;
        message.Text = new string('가', 400);
        foreach (var palette in ThemePalette.All)
        {
            Call(window, "ApplyTheme", palette.Id);
            foreach (var width in new[] { window.MinWidth, 800d, 810d, 919d, 920d, 1040d, 1380d, 1920d })
            {
                window.Width = width; window.Height = 720; window.UpdateLayout(); Pump();
                string detail = $"{palette.Id}/{width}";
                var root = (FrameworkElement)window.Content;
                if (width is 720 or 1380 && palette.Id is "Light" or "Dark")
                {
                    var longMessage = message.Text;
                    message.Text = original; window.UpdateLayout();
                    Capture(window, palette.Id + "-header", (int)width);
                    message.Text = longMessage; window.UpdateLayout();
                }
                Check(bar.ActualHeight <= 34 && documentArea.TranslatePoint(new Point(), root).Y <= 36,
                    $"Menu and toolbar did not fit on one row: {detail}");
                Check(status.IsVisible && status.TranslatePoint(new Point(), root).X + status.ActualWidth <= root.ActualWidth + 1,
                    $"Monitoring control clipped by a long status message: {detail}");
                var buttons = Descendants<ButtonBase>(bar).Where(b => b.IsVisible).OrderBy(b => b.TranslatePoint(new Point(), bar).X).ToList();
                var right = menu.TranslatePoint(new Point(), bar).X + menu.ActualWidth;
                foreach (var button in buttons)
                {
                    var pos = button.TranslatePoint(new Point(), bar);
                    Check(pos.X >= right - 1 && pos.Y >= -1 && pos.X + button.ActualWidth <= bar.ActualWidth + 1 &&
                          pos.Y + button.ActualHeight <= bar.ActualHeight + 1 && button.ActualWidth >= 26,
                          $"Clipped or overlapping toolbar action {button.Name} at {detail} x={pos.X} y={pos.Y} size={button.ActualWidth}x{button.ActualHeight} previousRight={right} bar={bar.ActualWidth}");
                    right = pos.X + button.ActualWidth;
                }
                Check(buttons.Count >= 11 && buttons.Contains(Field<Button>(window, "FavoriteOverflowButton")),
                    $"Missing toolbar actions at {detail}");
                Check(Descendants<System.Windows.Shapes.Path>(bar).Where(p => p.IsVisible && p.Data is not null).Count() >= 12,
                    $"Toolbar action glyphs missing at {detail}");
            }
        }
        message.Text = original;
        var font = Field<ToggleButton>(window, "FontOptionsButton");
        var popup = Field<Popup>(window, "FontOptionsPopup");
        font.SetCurrentValue(ToggleButton.IsCheckedProperty, true); Pump();
        Check(popup.IsOpen && Field<ComboBox>(window, "FontFamilyCombo").IsVisible, "Font options did not open");
        var size = Field<ComboBox>(window, "FontSizeCombo");
        size.Text = "23";
        Call(window, "CommitFontSize", size);
        Check(settings.EditorFontSize == 23 && Field<TextBlock>(window, "FontSizeLabel").Text == "23", "Font size did not update");
        popup.IsOpen = false; Pump();
        Check(font.IsChecked == false, "Font button stayed active after popup closed");
        Console.WriteLine("PASS one-row menu and tools at 720–1920 DIP in five themes, file monitoring and font options");
    }

    private static void VerifyFavorites(MainWindow window)
    {
        var tools = (ToolDescriptor[])typeof(MainWindow).GetField("TextTools", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var settings = Field<UserSettings>(window, "_settings");
        settings.FavoriteToolIds = tools.Select(tool => tool.Id).ToList();
        window.Width = 1040; window.Height = 720;
        Call(window, "RenderFavoriteTools"); window.UpdateLayout(); Pump();
        var overflow = Field<Button>(window, "FavoriteOverflowButton");
        Check(overflow.IsVisible && overflow.IsEnabled, "Pinned tools are overflowing without an accessible menu");
        Check(Field<System.Windows.Controls.Panel>(window, "FavoriteToolsPanel").Children.OfType<Button>().Any(button => button.Visibility == Visibility.Collapsed), "Narrow toolbar did not move any overflowing favorites");
        ContextMenu? openedMenu = null;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is ContextMenu menu && ReferenceEquals(menu.PlacementTarget, overflow)) openedMenu = menu;
        }));
        Call(window, "FavoriteOverflow_Click", overflow, new RoutedEventArgs()); Pump();
        Check(openedMenu is not null && openedMenu.IsOpen, "Favorites overflow did not open");
        try
        {
            var edit = openedMenu.Items.OfType<MenuItem>().Single(item => item.HasItems);
            Check(edit.Items.Count == tools.Length, "Favorites editor must include every tool");
            var items = openedMenu.Items.OfType<MenuItem>().Where(item => item.Tag is ToolDescriptor).ToArray();
            Check(items.Select(item => (item.Tag as ToolDescriptor)?.Id).SequenceEqual(settings.FavoriteToolIds), "Overflow omitted or reordered pinned favorites");
            Check(items.All(item => item.IsEnabled), "An overflow favorite is not reachable");
            var replace = items.Single(item => (item.Tag as ToolDescriptor)?.Id == TextToolIds.Replace);
            openedMenu.IsOpen = false;
            replace.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump();
            Check(Field<System.Windows.Controls.TabControl>(window, "ToolTabs").SelectedIndex == 1 && Field<TextBox>(window, "ReplaceFromBox").IsKeyboardFocused, "Overflow favorite did not open and focus the selected tool");
        }
        finally { openedMenu.IsOpen = false; }
        settings.FavoriteToolIds.Clear();
        Call(window, "RenderFavoriteTools"); Pump();
        Call(window, "FavoriteOverflow_Click", overflow, new RoutedEventArgs()); Pump();
        try
        {
            Check(openedMenu.IsOpen && openedMenu.Items.Count == 1, "Empty favorites must still offer editing");
            var edit = (MenuItem)openedMenu.Items[0];
            var choice = (MenuItem)edit.Items[0];
            choice.IsChecked = true;
            choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump();
            var mainChoice = (MenuItem)Field<MenuItem>(window, "EditFavoritesMenu").Items[0];
            Check(mainChoice.IsChecked && settings.FavoriteToolIds.SequenceEqual(new[] { tools[0].Id }),
                "Adding a favorite did not synchronize the Tools menu");
            mainChoice.IsChecked = false;
            mainChoice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump();
            Check(settings.FavoriteToolIds.Count == 0, "Tools menu could not remove the last favorite");
        }
        finally { openedMenu.IsOpen = false; }
        Console.WriteLine($"PASS all {tools.Length} pinned tools reachable in order from narrow-toolbar overflow");
    }

    private static void VerifySettings()
    {
        var legacy = JsonSerializer.Deserialize<UserSettings>("{}")!;
        Check(legacy.LastSearchField == "All" && legacy.SelectedToolTab == 0, "Old settings do not receive safe panel defaults");
        legacy.LastSearchField = "Exclude"; legacy.SelectedToolTab = 1; legacy.ToolPanelVisible = false; legacy.ToolPanelWidth = 417;
        var restored = JsonSerializer.Deserialize<UserSettings>(JsonSerializer.Serialize(legacy))!;
        Check(restored.LastSearchField == "Exclude" && restored.SelectedToolTab == 1 && !restored.ToolPanelVisible && restored.ToolPanelWidth == 417, "Panel settings JSON roundtrip failed");
        restored.LastSearchField = "invalid"; restored.SelectedToolTab = 99;
        typeof(SettingsService).GetMethod("Normalize", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { restored });
        Check(restored.LastSearchField == "All" && restored.SelectedToolTab is 0 or 1, "Invalid persisted panel settings were not normalized");
    }

    private static void RaiseEscape(UIElement source, Window window)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        source.RaiseEvent(args);
        if (args.Handled) return;
        args.RoutedEvent = Keyboard.KeyDownEvent;
        source.RaiseEvent(args);
    }

    private static T? Ancestor<T>(DependencyObject item) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(item); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is T match) return match;
        return null;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Capture(Window window, string theme, int width = 1040)
    {
        string directory = System.IO.Path.GetFullPath("artifacts/panel-ux/visual");
        System.IO.Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = System.IO.File.Create(System.IO.Path.Combine(directory, $"panel-{theme}-{width}-wpf.png"));
        encoder.Save(stream);
    }
}
