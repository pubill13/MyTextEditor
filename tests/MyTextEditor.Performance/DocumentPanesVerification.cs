using System.Reflection;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using MyTextEditor;
using MyTextEditor.Models;
using MyTextEditor.Services;
using Application = System.Windows.Application;
using MenuItem = System.Windows.Controls.MenuItem;
using TabControl = System.Windows.Controls.TabControl;
using Point = System.Windows.Point;

internal static class DocumentPanesVerification
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, Private)!.GetValue(target)!;
    private static object? Call(object target, string name, params object?[] args) => target.GetType().GetMethod(name, Private)!.Invoke(target, args);
    private static void Set(object target, string name, object value) => target.GetType().GetField(name, Private)!.SetValue(target, value);
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    public static int Run()
    {
        var savedSettings = JsonSerializer.Serialize(new UserSettings { WindowWidth = 720 });
        var restoredSettings = JsonSerializer.Deserialize<UserSettings>(savedSettings)!;
        typeof(SettingsService).GetMethod("Normalize", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [restoredSettings]);
        Check(restoredSettings.WindowWidth == 720, "Restored narrow window width must survive settings normalization");

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(ThemePalette.Get("Light").CreateResources());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OmniEdit;component/Themes/Controls.xaml", UriKind.Relative) });
        var window = new MainWindow { ShowInTaskbar = false, Topmost = true };
        Set(window, "_settingsReady", false);
        Field<DispatcherTimer>(window, "_settingsSaveTimer").Stop();
        Call(window, "StopFileSync");
        try
        {
            window.Show(); window.Activate(); Pump();
            var first = window.Documents[0];
            first.Editor.LoadUtf8(Encoding.UTF8.GetBytes("왼쪽 문서"));
            Call(window, "NewDocument", "", null);
            var second = window.Documents[1];
            second.Editor.LoadUtf8(Encoding.UTF8.GetBytes("오른쪽 문서"));
            second.Editor.ReplaceAll("오른쪽 수정");
            VerifyHeaderClicks(window, first, second);
            Field<MenuItem>(window, "SplitDocumentsMenuItem").IsChecked = true;
            Call(window, "ToggleDocumentSplit_Click", window, new RoutedEventArgs()); Pump();
            Check(window.LeftDocuments.SequenceEqual(new[] { first }) && window.RightDocuments.SequenceEqual(new[] { second }), "Split did not move current document right");
            Check(first.Editor.IsVisible && second.Editor.IsVisible, "Both native editors must be visible");
            VerifySplitSizing(window);
            VerifyHeaderClicks(window, first, second);
            first.Editor.FocusEditor(); Pump();
            Call(window, "Undo_Click", window, new RoutedEventArgs());
            Check(second.Text == "오른쪽 수정", "Left Undo affected right document");
            second.Editor.FocusEditor(); Pump();
            Call(window, "Undo_Click", window, new RoutedEventArgs());
            Check(second.Text == "오른쪽 문서", "Moved document lost Undo or active pane routing");
            second.Editor.Redo();
            Field<MenuItem>(window, "SplitDocumentsMenuItem").IsChecked = false;
            Call(window, "ToggleDocumentSplit_Click", window, new RoutedEventArgs()); Pump();
            Check(window.LeftDocuments.Count == 2 && window.RightDocuments.Count == 0 && second.Text == "오른쪽 수정", "Unsplit lost document content");
            VerifyTabReorder(window, first, second);
            VerifyDragTargets(window, second);
            second.Editor.MarkSaved(); second.IsModified = false;
            Call(window, "NewDocument", "", null); Pump();
            var tabs = Field<TabControl>(window, "DocumentTabs");
            var tab = (System.Windows.Controls.TabItem)tabs.ItemContainerGenerator.ContainerFromItem(window.Documents.Last());
            tab.Focus(); Pump();
            Check(tab.IsKeyboardFocused, "Expected tab header focus before Ctrl+W");
            for (var remaining = 2; remaining >= 0; remaining--)
            {
                SendCloseKeys();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (window.Documents.Count > remaining && watch.ElapsedMilliseconds < 2500) { Thread.Sleep(10); Pump(); }
                Check(window.Documents.Count == remaining, $"Repeated Ctrl+W: expected {remaining}, actual {window.Documents.Count}, selected={Field<TabControl>(window, "DocumentTabs").SelectedIndex}, focus={System.Windows.Input.Keyboard.FocusedElement?.GetType().Name}");
            }
            Console.WriteLine("PASS split/unsplit native editors, active-pane Undo, document preservation and three consecutive Ctrl+W closes");
            VerifyDocumentTabSession(window);
            return 0;
        }
        finally
        {
            Field<DispatcherTimer>(window, "_settingsSaveTimer").Stop();
            foreach (var document in window.Documents) document.Editor.ReleaseResources();
            Set(window, "_allowClose", true); window.Close(); app.Shutdown();
        }
    }

    private static void VerifyDocumentTabSession(MainWindow window)
    {
        var directory = Directory.CreateTempSubdirectory("OmniEdit-tab-session-");
        var first = Path.Combine(directory.FullName, "first.txt");
        var second = Path.Combine(directory.FullName, "second.txt");
        var third = Path.Combine(directory.FullName, "third.txt");
        var missing = Path.Combine(directory.FullName, "missing.txt");
        foreach (var path in new[] { first, second, third, missing }) File.WriteAllText(path, Path.GetFileName(path));
        MainWindow? restarted = null;
        try
        {
            WaitFor(window.OpenStartupFilesAsync([second, first, missing, third]));
            Call(window, "SetDocumentSplit", true);
            var active = window.Documents.Single(document => document.FilePath == third);
            Call(window, "MoveToPane", active, true);
            Call(window, "NewDocument", "", null);
            var session = (DocumentTabSession)Call(window, "CaptureDocumentTabSession", active)!;
            File.Delete(missing);

            restarted = (MainWindow)Activator.CreateInstance(typeof(MainWindow), Private, null, [false], null)!;
            restarted.ShowInTaskbar = false;
            Set(restarted, "_settingsReady", false);
            Call(restarted, "StopFileSync");
            Field<UserSettings>(restarted, "_settings").DocumentTabs =
                JsonSerializer.Deserialize<DocumentTabSession>(JsonSerializer.Serialize(session))!;
            restarted.Show();
            WaitFor((Task)Call(restarted, "RestoreDocumentTabsAsync")!);
            Check(restarted.LeftDocuments.Select(document => document.FilePath).SequenceEqual(new[] { second, first }) &&
                restarted.RightDocuments.Select(document => document.FilePath).SequenceEqual(new[] { third }),
                "Restart must restore saved tabs in pane order and skip missing files and untitled buffers");
            Check(((DocumentViewModel?)typeof(MainWindow).GetProperty("CurrentDocument", Private)!.GetValue(restarted))?.FilePath == third &&
                restarted.Documents.All(document => document.Text == Path.GetFileName(document.FilePath) && !document.IsModified),
                "Restart must select the former active tab and load saved disk content");
            Console.WriteLine("PASS restart document tabs, order, split, active tab and missing/untitled files");
        }
        finally
        {
            if (restarted is not null)
            {
                foreach (var document in restarted.Documents) document.Editor.ReleaseResources();
                Set(restarted, "_allowClose", true);
                restarted.Close();
            }
            foreach (var file in new[] { first, second, third, missing }) File.Delete(file);
            directory.Delete();
        }
    }

    private static void WaitFor(Task task)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("Document tab restore timed out");
            Pump();
        }
        task.GetAwaiter().GetResult();
    }

    private static void VerifyTabReorder(MainWindow window, DocumentViewModel first, DocumentViewModel second)
    {
        Set(window, "_dragDocument", second);
        Set(window, "_tabDropRight", false);
        Set(window, "_tabDropIndex", 0);
        Call(window, "FinishDocumentTabDrag", true); Pump();
        Check(window.LeftDocuments.SequenceEqual(new[] { second, first }), "Same-pane tab reorder did not move the dragged tab to the requested index");
        Check(typeof(MainWindow).GetProperty("CurrentDocument", Private)!.GetValue(window) == second, "Tab reorder changed the active document");

        Set(window, "_dragDocument", second);
        Set(window, "_tabDropRight", false);
        Set(window, "_tabDropIndex", 1);
        Call(window, "FinishDocumentTabDrag", true); Pump();
        Check(window.LeftDocuments.SequenceEqual(new[] { first, second }), "Same-pane tab reorder could not restore the original order");
        DragTabBefore(window, second, first);
        Check(window.LeftDocuments.SequenceEqual(new[] { second, first }), "Physical same-pane tab drag did not reorder the tabs");
        DragTabBefore(window, first, second);
        Check(window.LeftDocuments.SequenceEqual(new[] { first, second }), "Physical same-pane tab drag could not restore the tab order");
        Console.WriteLine("PASS same-pane document tab reorder preserves order and active document");
    }

    private static void VerifyDragTargets(MainWindow window, DocumentViewModel document)
    {
        var grid = Field<System.Windows.Controls.Grid>(window, "DocumentPanesGrid");
        Check(Call(window, "ResolveDocumentTabDrop", new Point(grid.ActualWidth / 2, 80)) is null, "Editor center must not split accidentally");
        var splitBoundary = grid.ActualWidth - Math.Min(280, grid.ActualWidth / 3);
        Check(Call(window, "ResolveDocumentTabDrop", new Point(splitBoundary - 2, 80)) is null, "Drop just outside the split area must stay neutral");
        Check((bool?)Call(window, "ResolveDocumentTabDrop", new Point(splitBoundary + 2, 80)) == true, "Drop inside the expanded area must offer split");
        Check(Call(window, "ResolveDocumentTabDrop", new Point(-10, 80)) is null, "Outside editor must cancel drop");
        Set(window, "_dragDocument", document); Set(window, "_tabDropRight", true);
        Call(window, "ShowDocumentTabDropPreview");
        Check(Field<System.Windows.Controls.Primitives.Popup>(window, "_tabDropPreview").IsOpen, "Native-airspace split preview must open");
        Call(window, "FinishDocumentTabDrag", true); Pump();
        Check(window.RightDocuments.Contains(document) && document.Text == "오른쪽 수정", "Drag split lost document");
        Check((bool?)Call(window, "ResolveDocumentTabDrop", new Point(5, 80)) == false, "Left pane must accept return drop");
        Set(window, "_dragDocument", document); Set(window, "_tabDropRight", false);
        Call(window, "FinishDocumentTabDrag", false);
        Check(window.RightDocuments.Contains(document), "Cancelled drop moved document");
        Set(window, "_dragDocument", document); Set(window, "_tabDropRight", false);
        Call(window, "FinishDocumentTabDrag", true); Pump();
        Check(window.LeftDocuments.Contains(document) && window.RightDocuments.Count == 0, "Return drag did not move left");
        document.Editor.Undo(); Check(document.Text == "오른쪽 문서", "Drag lost Undo history"); document.Editor.Redo();
        Field<MenuItem>(window, "SplitDocumentsMenuItem").IsChecked = false;
        Call(window, "ToggleDocumentSplit_Click", window, new RoutedEventArgs()); Pump();
        DragTab(window, document, new Point(splitBoundary + 10, grid.ActualHeight / 2));
        Check(window.RightDocuments.Contains(document), "Physical mouse drag across native editor did not split");
        DragTab(window, document, new Point(20, grid.ActualHeight / 2));
        Check(window.LeftDocuments.Contains(document), "Physical mouse drag back across native editor failed");
        Field<MenuItem>(window, "SplitDocumentsMenuItem").IsChecked = false;
        Call(window, "ToggleDocumentSplit_Click", window, new RoutedEventArgs()); Pump();
        Console.WriteLine("PASS tab drag edge targeting, native preview, cancellation, bidirectional move and Undo preservation");
    }

    private static void VerifySplitSizing(MainWindow window)
    {
        var restoreWidth = window.Width;
        var tools = Field<System.Windows.Controls.ColumnDefinition>(window, "ToolColumn");
        var preferredTools = tools.Width;
        var left = Field<System.Windows.Controls.ColumnDefinition>(window, "LeftDocumentColumn");
        var right = Field<System.Windows.Controls.ColumnDefinition>(window, "RightDocumentColumn");
        var splitter = Field<System.Windows.Controls.GridSplitter>(window, "DocumentPaneSplitter");
        Call(window, "SetToolsVisible", true, false);
        window.WindowState = WindowState.Normal;
        window.Width = 1200;
        tools.Width = new GridLength(600);
        window.UpdateLayout(); Pump();
        Check(Math.Abs(left.ActualWidth - right.ActualWidth) <= 1, "New split must open at 50:50");
        var start = splitter.PointToScreen(new Point(splitter.ActualWidth / 2, splitter.ActualHeight / 2));
        DragPointer(start, new Point(start.X + 90, start.Y));
        Check(left.ActualWidth - right.ActualWidth > 90, "Dragging the splitter must resize both panes");
        var ratio = left.Width.Value / (left.Width.Value + right.Width.Value);
        Call(window, "SetDocumentSplit", true);
        window.Width = window.MinWidth;
        window.UpdateLayout(); Pump();
        Check(left.ActualWidth >= 112 && right.ActualWidth >= 112 &&
            left.ActualWidth + right.ActualWidth + splitter.ActualWidth >= 240, "Narrow split must keep both panes usable");
        Check(tools.ActualWidth < 600 && tools.Width.Value == 600, "Narrow window must cap the tools panel without losing its preferred width");
        window.Width = 1200;
        window.UpdateLayout(); Pump();
        Check(Math.Abs(left.ActualWidth / (left.ActualWidth + right.ActualWidth) - ratio) < 0.01 && Math.Abs(tools.ActualWidth - 600) <= 1,
            "Widening must recover the split ratio and preferred panel width");
        tools.Width = preferredTools;
        window.Width = restoreWidth;
        window.UpdateLayout(); Pump();
        Console.WriteLine("PASS physical splitter resize, narrow split bounds and width restoration");
    }

    private static void VerifyHeaderClicks(MainWindow window, params DocumentViewModel[] documents)
    {
        for (var repeat = 0; repeat < 4; repeat++)
        foreach (var document in documents)
        {
            var tabs = Field<TabControl>(window, window.RightDocuments.Contains(document) ? "RightDocumentTabs" : "DocumentTabs");
            var old = tabs.SelectedItem as DocumentViewModel;
            old?.Editor.FocusEditor(); Pump();
            var header = (System.Windows.Controls.TabItem)tabs.ItemContainerGenerator.ContainerFromItem(document);
            var point = header.PointToScreen(new Point(18, header.ActualHeight / 2));
            SetCursorPos((int)point.X, (int)point.Y); Pump();
            mouse_event(2, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(30); Pump();
            mouse_event(4, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(30); Pump();
            Check(tabs.SelectedItem == document, "Header click failed to select requested document");
            Check(typeof(MainWindow).GetProperty("CurrentDocument", Private)!.GetValue(window) == document,
                "Header click did not activate the requested pane");
            Check(document.Editor.IsVisible && (old == document || old is null || !old.Editor.IsVisible),
                "Header selection and visible native editor disagree");
            Check(System.Windows.Input.Mouse.Captured is null, "Plain tab click left mouse captured");
        }
        Console.WriteLine("PASS repeated physical tab clicks from native editor focus");
    }

    private static void DragTab(MainWindow window, DocumentViewModel document, Point destination)
    {
        var grid = Field<System.Windows.Controls.Grid>(window, "DocumentPanesGrid");
        var tabs = Field<TabControl>(window, window.RightDocuments.Contains(document) ? "RightDocumentTabs" : "DocumentTabs");
        var header = (System.Windows.Controls.TabItem)tabs.ItemContainerGenerator.ContainerFromItem(document);
        var start = header.PointToScreen(new Point(18, header.ActualHeight / 2));
        var end = grid.PointToScreen(destination);
        DragPointer(start, end);
    }

    private static void DragPointer(Point start, Point end)
    {
        SetCursorPos((int)start.X, (int)start.Y); Pump();
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(30); Pump();
        try
        {
            for (var step = 1; step <= 12; step++)
            {
                SetCursorPos((int)(start.X + (end.X - start.X) * step / 12), (int)(start.Y + (end.Y - start.Y) * step / 12));
                Thread.Sleep(20); Pump();
            }
        }
        finally { mouse_event(4, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(30); Pump(); }
    }

    private static void DragTabBefore(MainWindow window, DocumentViewModel dragged, DocumentViewModel before)
    {
        var tabs = Field<TabControl>(window, "DocumentTabs");
        var source = (System.Windows.Controls.TabItem)tabs.ItemContainerGenerator.ContainerFromItem(dragged);
        var target = (System.Windows.Controls.TabItem)tabs.ItemContainerGenerator.ContainerFromItem(before);
        var start = source.PointToScreen(new Point(18, source.ActualHeight / 2));
        var end = target.PointToScreen(new Point(3, target.ActualHeight / 2));
        SetCursorPos((int)start.X, (int)start.Y); Pump();
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(30); Pump();
        try
        {
            for (var step = 1; step <= 10; step++)
            {
                SetCursorPos((int)(start.X + (end.X - start.X) * step / 10), (int)(start.Y + (end.Y - start.Y) * step / 10));
                Thread.Sleep(20); Pump();
            }
        }
        finally { mouse_event(4, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(30); Pump(); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    private static void SendCloseKeys()
    {
        try
        {
            keybd_event(0x11, 0, 0, UIntPtr.Zero); Thread.Sleep(30); Pump();
            keybd_event(0x57, 0, 0, UIntPtr.Zero); Thread.Sleep(30); Pump();
        }
        finally { keybd_event(0x57, 0, 2, UIntPtr.Zero); keybd_event(0x11, 0, 2, UIntPtr.Zero); Thread.Sleep(30); Pump(); }
    }
}
