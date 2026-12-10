using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using MyTextEditor.Controls;
using MyTextEditor.Core;
using MyTextEditor.Core.Models;
using MyTextEditor.Diff;
using MyTextEditor.Help;
using MyTextEditor.Models;
using MyTextEditor.Macros;
using MyTextEditor.Core.Macros;
using Application = System.Windows.Application;
using Forms = System.Windows.Forms;

internal static class Program
{
    private const int TargetCharacters = 30_000_000;

    [STAThread]
    private static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception exception)
        {
            // Fail with a usable exit code instead of leaving a Windows crash dialog holding the DLLs.
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        if (args.Contains("--editor-shortcuts"))
        {
            var shortcutApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try { VerifyEditorShortcutsAndRelease(); return 0; }
            finally { shortcutApp.Shutdown(); }
        }
        if (args.Contains("--merge-exploration")) return MergeExplorationVerification.Run(args.FirstOrDefault(arg => arg.StartsWith("--cases="))?[8..]);
        if (args.Contains("--merge-source-exploration")) return MergeSourceExploration.Run(args.FirstOrDefault(arg => arg.StartsWith("--cases="))?[8..]);
        if (args.Contains("--merge-workflow-exploration")) return MergeWorkflowExploration.Run();
        if (args.Contains("--merge-scroll")) return MergeScrollVerification.Run();
        if (args.Contains("--diff-highlight-cache")) return DiffHighlightVerification.Run();
        if (args.Contains("--merge-responsiveness")) return MergeResponsivenessVerification.Run(args.Contains("--baseline"), args.Contains("--large"));
        if (args.Contains("--merge-window-order")) return MergeResponsivenessVerification.WindowRun(args.Contains("--baseline"));
        if (args.Contains("--merge-external-changes")) return MergeExternalChangesVerification.Run();
        if (args.Contains("--transform-audit")) return TransformAuditVerification.Run();
        if (args.Contains("--transform-audit-large")) return TransformAuditVerification.Run(large: true);
        if (args.Contains("--transform-audit-join")) return TransformAuditVerification.Run(large: true, joinOnly: true);
        if (args.Contains("--tool-window-appearance")) return ToolWindowAppearanceVerification.Run();
        if (args.Contains("--document-transfer-stress")) return DocumentTransferStressVerification.Run();
        if (args.Contains("--document-window-stress")) return DocumentTransferStressVerification.Run(windowLifetimeOnly: true);
        if (args.Contains("--recovery-store")) return RecoveryStoreVerification.Run(args);
        if (args.Contains("--recovery-ui")) return RecoveryIntegrationVerification.Run();
        if (args.Length >= 2 && args[0] == "--instance199") return Instance199Verification.Run(args[1]);
        if (args.Contains("--file-open-burst")) return FileOpenBurstVerification.Run();
        if (args.Length >= 2 && args[0] == "--file-open-processes") return FileOpenBurstVerification.RunProcesses(args[1]);
        if (args.Length > 0 && args[0] == "--large-workspace")
            return LargeWorkspaceVerification.Run(args.Length > 1 ? int.Parse(args[1]) : 4, args.Length > 2 ? int.Parse(args[2]) : 8);
        if (args.Length > 0 && args[0] == "--native-buffer-memory")
            return LargeWorkspaceVerification.RunNativeMemory(args.Length > 1 ? int.Parse(args[1]) : 30, args.Contains("--default-styles"));
        if (args.Contains("--transform-work")) return TransformWorkVerification.Run();
        if (args.Contains("--density198")) return Density198Verification.Run();
        if (args.Contains("--ux198")) return Ux198Verification.Run();
        if (args.Contains("--ux197")) return Ux197Verification.Run();
        if (args.Contains("--verify-tools-window")) return ToolsWindowVerification.Run();
        if (args.Contains("--results-close")) return ResultsCloseVerification.Run();
        if (args.Contains("--tab-visibility")) return TabVisibilityVerification.Run();
        if (args.Contains("--selection-occurrences")) return SelectionOccurrenceVerification.Run();
        if (args.Contains("--selection-ux")) return SelectionUxVerification.Run();
        if (args.Contains("--panel-ux")) return PanelUxVerification.Run();
        if (args.Contains("--folder-shortcut")) return SearchActionsVerification.Run(folderShortcutOnly: true);
        if (args.Contains("--search-actions")) return SearchActionsVerification.Run();
        if (args.Contains("--search-navigation")) return SearchActionsVerification.Run(navigationOnly: true);
        if (args.Contains("--v18")) return V18Verification.Run();
        if (args.Contains("--folder-stress")) return FolderCompareVerification.RunStress(args.Contains("--baseline"),
            int.TryParse(args.FirstOrDefault(arg => arg.StartsWith("--files="))?[8..], out var folderFiles) ? folderFiles : 10000,
            args.FirstOrDefault(arg => arg.StartsWith("--fixture="))?[10..] ?? "empty");
        if (args.Contains("--folder-demo")) return FolderCompareVerification.RunDemo(args.Last());
        if (args.Contains("--folder-compare")) return FolderCompareVerification.Run();
        if (args.Contains("--folder-input")) return FolderCompareVerification.Run(inputOnly: true);
        if (args.Contains("--omni-merge")) return OmniMergeVerification.Run();
        if (args.Contains("--omni-theme")) return OmniThemeVerification.Run();
        if (args.Contains("--omni-search")) return OmniSearchVerification.Run();
        if (args.Contains("--document-detach")) return DocumentDetachVerification.Run();
        if (args.Contains("--document-panes")) return DocumentPanesVerification.Run();
        if (args.Contains("--file-sync")) return FileSyncVerification.Run();
        if (args.Contains("--file-sync-demo")) return FileSyncVerification.Run(liveDemo: true);
        if (args.Contains("--word-wrap")) return WordWrapVerification.Run();
        if (args.Contains("--document-display")) return DocumentDisplayVerification.Run();
        if (args.Contains("--document-menu")) return DocumentMenuVerification.Run();
        if (args.Contains("--merge-clarity")) return MergeClarityVerification.Run();
        if (args.Contains("--help-layout")) return HelpLayoutVerification.Run();
        if (args.Contains("--result-font")) return SearchResultFontVerification.Run();
        if (args.Contains("--merge-110")) return Merge110Verification.Run();
        if (args.Contains("--merge-lifetime")) return MergeLifetimeVerification.Run();
        if (args.Contains("--merge-independent")) return MergeIndependentVerification.Run();
        if (args.Length >= 2 && args[0] == "--large-file")
            return LargeFileBenchmark.Run(args[1], args.Length > 2 ? args[2] : "prefix");
        if (args.Contains("--macros"))
        {
            var macroApplication = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            macroApplication.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/OmniEdit;component/Themes/Light.xaml", UriKind.Relative)
            });
            macroApplication.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/OmniEdit;component/Themes/Controls.xaml", UriKind.Relative)
            });
            VerifyMacroIntegration();
            macroApplication.Shutdown();
            return 0;
        }
        var path = Path.Combine(Path.GetTempPath(), "MyTextEditor-30m-utf8.log");
        EnsureFixture(path);
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        MergeKeysVerification.Verify();
        VerifyEditorShortcutsAndRelease();
        VerifyEditorRoundTrip();
        VerifyDiffTabAndMergeUndo();
        VerifyDiffWorkspaceTabsAndDrop();
        VerifyHelpCatalog();
        VerifySettingsModels();
        VerifyMacroIntegration();
        var times = new List<double>();
        for (var run = 1; run <= 3; run++)
        {
            var host = new ScintillaEditorHost();
            var window = new Window { Width = 800, Height = 500, Content = host, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow };
            window.Show();
            var stopwatch = Stopwatch.StartNew();
            var buffer = new DocumentFileService().LoadBufferAsync(path).GetAwaiter().GetResult();
            host.LoadUtf8(buffer.Utf8Buffer);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
            stopwatch.Stop();
            times.Add(stopwatch.Elapsed.TotalSeconds);
            Console.WriteLine($"run {run}: {stopwatch.Elapsed.TotalSeconds:F3}s ({buffer.Utf8Buffer.Length:N0} bytes, {host.LineCount:N0} lines)");
            var closeStopwatch = Stopwatch.StartNew();
            host.ReleaseResources();
            window.Close();
            closeStopwatch.Stop();
            if (closeStopwatch.Elapsed > TimeSpan.FromSeconds(1.5))
                throw new InvalidOperationException($"30MB 편집기 해제가 종료 기준을 초과했습니다: {closeStopwatch.Elapsed.TotalSeconds:F3}s");
            Console.WriteLine($"release {run}: {closeStopwatch.Elapsed.TotalSeconds:F3}s (target <= 1.500s)");
        }
        application.Shutdown();
        times.Sort();
        var median = times[1];
        Console.WriteLine($"median: {median:F3}s; target: <= 2.000s");
        return median <= 2 ? 0 : 1;
    }

    private static void VerifyEditorRoundTrip()
    {
        const string original = "첫 줄\0값\r\n둘째 😀";
        const string replacement = "변경된 한 줄\n다음 줄";
        var host = new ScintillaEditorHost();
        var window = new Window { Width = 400, Height = 240, Content = host, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow };
        window.Show();
        host.LoadUtf8(new UTF8Encoding(false, true).GetBytes(original));
        if (host.GetText() != original || host.IsModified || host.CanUndo)
            throw new InvalidOperationException("Scintilla UTF-8 초기 로드 상태가 올바르지 않습니다.");
        var koreanAndNul = host.GetLineTextRange(0, 2, 2);
        var emoji = host.GetLineTextRange(1, 3, 2);
        if (host.GetTextRange(koreanAndNul) != "줄\0" || host.GetTextRange(emoji) != "😀")
            throw new InvalidOperationException("Diff 인라인 범위가 한글·NUL·이모지 문자 위치를 보존하지 못했습니다.");
        try
        {
            host.GetLineTextRange(1, 4, 1);
            throw new InvalidOperationException("UTF-16 surrogate 중간 범위를 허용했습니다.");
        }
        catch (ArgumentException) { }

        host.ReplaceAll(replacement);
        if (host.GetText() != replacement || !host.IsModified || !host.CanUndo)
            throw new InvalidOperationException("Scintilla 일괄 변경 상태가 올바르지 않습니다.");
        host.Undo();
        if (host.GetText() != original)
            throw new InvalidOperationException("Scintilla 일괄 변경이 한 번의 Undo로 복원되지 않았습니다.");
        host.Redo();
        if (host.GetText() != replacement)
            throw new InvalidOperationException("Scintilla Redo가 변경 내용을 복원하지 않았습니다.");
        host.ReleaseResources();
        window.Close();
        Console.WriteLine("PASS Scintilla UTF-8/NUL round-trip and single-step Undo/Redo");
    }

    private static void VerifyEditorShortcutsAndRelease()
    {
        var host = new ScintillaEditorHost();
        var input = new System.Windows.Controls.TextBox();
        var panel = new System.Windows.Controls.DockPanel();
        System.Windows.Controls.DockPanel.SetDock(input, System.Windows.Controls.Dock.Top);
        panel.Children.Add(input); panel.Children.Add(host);
        var window = new Window { Content = panel, Width = 800, Height = 500, ShowInTaskbar = false };
        window.Show(); window.Activate(); host.FocusEditor();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if (!host.IsEditorFocused) throw new InvalidOperationException("Shortcut verification requires native editor focus.");
        var editor = typeof(ScintillaEditorHost).GetField("_editor", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(host)
            ?? throw new InvalidOperationException("Scintilla editor instance was not found.");
        var processCmdKey = editor.GetType().GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Scintilla command-key hook was not found.");
        var expected = new (Forms.Keys Keys, EditorShortcut Shortcut)[]
        {
            (Forms.Keys.Control | Forms.Keys.N, EditorShortcut.NewDocument),
            (Forms.Keys.Control | Forms.Keys.G, EditorShortcut.GoToLine),
            (Forms.Keys.Control | Forms.Keys.Add, EditorShortcut.ZoomIn),
            (Forms.Keys.Control | Forms.Keys.Subtract, EditorShortcut.ZoomOut),
            (Forms.Keys.Control | Forms.Keys.D0, EditorShortcut.ZoomReset),
            (Forms.Keys.Control | Forms.Keys.O, EditorShortcut.OpenDocument),
            (Forms.Keys.Control | Forms.Keys.S, EditorShortcut.SaveDocument),
            (Forms.Keys.Control | Forms.Keys.Shift | Forms.Keys.S, EditorShortcut.SaveDocumentAs),
            (Forms.Keys.Control | Forms.Keys.W, EditorShortcut.CloseDocument),
            (Forms.Keys.Control | Forms.Keys.F4, EditorShortcut.CloseDocument),
            (Forms.Keys.Control | Forms.Keys.Shift | Forms.Keys.W, EditorShortcut.CloseAllDocuments),
            (Forms.Keys.Control | Forms.Keys.F, EditorShortcut.Find),
            (Forms.Keys.Control | Forms.Keys.H, EditorShortcut.Replace),
            (Forms.Keys.Control | Forms.Keys.Tab, EditorShortcut.NextDocument),
            (Forms.Keys.Control | Forms.Keys.Shift | Forms.Keys.Tab, EditorShortcut.PreviousDocument),
            (Forms.Keys.Control | Forms.Keys.PageUp, EditorShortcut.PreviousDocument),
            (Forms.Keys.Control | Forms.Keys.PageDown, EditorShortcut.NextDocument),
            (Forms.Keys.F3, EditorShortcut.FindNext),
            (Forms.Keys.Shift | Forms.Keys.F3, EditorShortcut.FindPrevious),
            (Forms.Keys.F1, EditorShortcut.Help),
            (Forms.Keys.Alt | Forms.Keys.Up, EditorShortcut.PreviousDifference),
            (Forms.Keys.Alt | Forms.Keys.Down, EditorShortcut.NextDifference),
            (Forms.Keys.Alt | Forms.Keys.Left, EditorShortcut.MergeRightToLeft),
            (Forms.Keys.Alt | Forms.Keys.Right, EditorShortcut.MergeLeftToRight)
        };
        EditorShortcut? requested = null;
        host.ShortcutRequested += (_, args) => { requested = args.Shortcut; args.Handled = true; };
        foreach (var item in expected)
        {
            requested = null;
            var arguments = new object[] { Forms.Message.Create(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero), item.Keys };
            if (processCmdKey.Invoke(editor, arguments) is not true || requested != item.Shortcut)
                throw new InvalidOperationException($"Editor shortcut was not forwarded: {item.Keys}.");
        }
        foreach (var key in new[] { Forms.Keys.Control | Forms.Keys.Z, Forms.Keys.Control | Forms.Keys.Y, Forms.Keys.Control | Forms.Keys.X,
                     Forms.Keys.Control | Forms.Keys.C, Forms.Keys.Control | Forms.Keys.V, Forms.Keys.Control | Forms.Keys.A })
        {
            requested = null;
            var arguments = new object[] { Forms.Message.Create(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero), key };
            processCmdKey.Invoke(editor, arguments);
            if (requested is not null) throw new InvalidOperationException($"Editor command was intercepted: {key}.");
        }
        input.Focus();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if (host.IsEditorFocused || !input.IsKeyboardFocused)
            throw new InvalidOperationException("Could not move focus to the WPF input for accelerator verification.");
        foreach (var key in new[] { Forms.Keys.Alt | Forms.Keys.Down, Forms.Keys.Control | Forms.Keys.S })
        {
            requested = null;
            var arguments = new object[] { Forms.Message.Create(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero), key };
            if (processCmdKey.Invoke(editor, arguments) is not false || requested is not null)
                throw new InvalidOperationException($"Unfocused native editor intercepted a WPF command: {key}.");
        }
        var releaseStopwatch = Stopwatch.StartNew();
        host.ReleaseResources();
        releaseStopwatch.Stop();
        if (releaseStopwatch.Elapsed > TimeSpan.FromMilliseconds(500))
            throw new InvalidOperationException($"빈 편집기 해제가 종료 기준을 초과했습니다: {releaseStopwatch.Elapsed.TotalMilliseconds:F0}ms");
        host.ReleaseResources();
        window.Close();
        Console.WriteLine($"PASS editor shortcut forwarding and idempotent resource release ({releaseStopwatch.Elapsed.TotalMilliseconds:F0}ms)");
    }

    private static void VerifyDiffTabAndMergeUndo()
    {
        var callbacks = new DiffWindowCallbacks
        {
            GetSourceRevision = _ => -1,
            GetSourceSnapshot = _ => null,
            ApplyToSourceAsync = (_, _, _, _) => Task.FromResult(false),
            SaveSourceAsync = _ => Task.FromResult(false),
            CreateDocumentAsync = (_, _) => Task.CompletedTask,
            SettingsChanged = _ => { }
        };
        var view = new DiffTabView(
            new DiffEndpoint { Kind = DiffEndpointKind.Clipboard, DisplayName = "left", Text = "a\nold", IsReadOnly = false, NewLine = "\n" },
            new DiffEndpoint { Kind = DiffEndpointKind.Clipboard, DisplayName = "right", Text = "a\nnew", IsReadOnly = false, NewLine = "\n" },
            new DiffWindowOptions(), callbacks, new DiffAppearance("Consolas", 12, false));
        var window = new Window
        {
            Content = view,
            Width = 1000,
            Height = 600,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.ToolWindow
        };
        view.SetActive(true);
        window.Show();

        var resultField = typeof(DiffTabView).GetField("_result", BindingFlags.Instance | BindingFlags.NonPublic)!;
        PumpDispatcherUntil(() => resultField.GetValue(view) is TextDiffResult, TimeSpan.FromSeconds(3));
        var copyDifferenceButton = (System.Windows.UIElement)typeof(DiffTabView)
            .GetField("CopyDifferenceButton", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
        if (!copyDifferenceButton.IsEnabled)
            throw new InvalidOperationException("최초 비교 뒤 차이 복사 버튼이 활성화되지 않았습니다.");
        var merge = typeof(DiffTabView).GetMethod("MergeCurrent", BindingFlags.Instance | BindingFlags.NonPublic)!;
        merge.Invoke(view, [DiffSide.Left]);
        var rightEditor = (ScintillaEditorHost)typeof(DiffTabView)
            .GetField("_rightEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
        if (rightEditor.GetText() != "a\nold")
            throw new InvalidOperationException("Diff 블록 병합 결과가 올바르지 않습니다.");
        rightEditor.Undo();
        if (rightEditor.GetText() != "a\nnew")
            throw new InvalidOperationException("Diff 블록 병합이 한 번의 Undo로 복원되지 않았습니다.");
        var rightReadOnly = (System.Windows.Controls.CheckBox)typeof(DiffTabView)
            .GetField("RightReadOnlyCheck", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
        var copyAllRight = (System.Windows.UIElement)typeof(DiffTabView)
            .GetField("CopyAllRightButton", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
        rightReadOnly.IsChecked = true;
        if (copyAllRight.IsEnabled)
            throw new InvalidOperationException("읽기 전용 대상의 전체 병합 버튼이 활성화되어 있습니다.");
        rightReadOnly.IsChecked = false;
        PumpDispatcherUntil(() => resultField.GetValue(view) is TextDiffResult, TimeSpan.FromSeconds(3));
        merge.Invoke(view, [DiffSide.Left]);
        rightEditor.Undo();
        if (rightEditor.GetText() != "a\nnew")
            throw new InvalidOperationException("잠금 해제 후 병합이 한 번의 Undo로 복원되지 않았습니다.");

        view.ReleaseResources();
        window.Content = null;
        window.Close();
        Console.WriteLine("PASS tabbed Diff compare, merge, and single-step Undo");
    }

    private static void VerifyHelpCatalog()
    {
        if (HelpCatalog.Topics.Count < 15)
            throw new InvalidOperationException("도움말의 필수 주제가 누락되었습니다.");
        if (!HelpCatalog.Search(HelpCatalog.Topics, "병합").Any(topic => topic.Title.Contains("병합")))
            throw new InvalidOperationException("도움말 제목 검색이 동작하지 않습니다.");
        if (HelpCatalog.Search(HelpCatalog.Topics, "Ctrl+Shift+Tab").Count == 0)
            throw new InvalidOperationException("도움말 본문·단축키 검색이 동작하지 않습니다.");
        if (HelpCatalog.Search(HelpCatalog.Topics, "존재하지-않는-도움말-검색어").Count != 0)
            throw new InvalidOperationException("도움말 결과 없음 처리가 올바르지 않습니다.");
        Console.WriteLine("PASS searchable Help catalog and complete topic set");
    }

    private static void VerifyDiffWorkspaceTabsAndDrop()
    {
        var callbacks = new DiffWindowCallbacks
        {
            GetSourceRevision = _ => -1,
            GetSourceSnapshot = _ => null,
            GetOpenDocuments = () => [],
            ApplyToSourceAsync = (_, _, _, _) => Task.FromResult(false),
            SaveSourceAsync = _ => Task.FromResult(false),
            CreateDocumentAsync = (_, _) => Task.CompletedTask,
            SettingsChanged = _ => { }
        };
        var workspace = new DiffWorkspaceWindow(
            new DiffWindowOptions(), callbacks, new DiffAppearance("Consolas", 12, false))
        {
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.ToolWindow
        };
        workspace.Show();
        var initial = workspace.OpenEmptyTab();
        if (!ReferenceEquals(initial, workspace.OpenEmptyTab()) || workspace.ComparisonCount != 1)
            throw new InvalidOperationException("비교 버튼이 완전히 빈 탭을 재사용하지 않습니다.");

        var directory = Path.Combine(Path.GetTempPath(), $"MyTextEditor-diff-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var leftPath = Path.Combine(directory, "left.txt");
            var rightPath = Path.Combine(directory, "right.txt");
            var ignoredPath = Path.Combine(directory, "ignored.txt");
            File.WriteAllText(leftPath, string.Empty);
            File.WriteAllText(rightPath, "right\n");
            File.WriteAllText(ignoredPath, "ignored\n");
            var failedDrop = workspace.OpenDroppedFilesAsync([leftPath, Path.Combine(directory, "missing.txt")]);
            PumpDispatcherUntil(() => failedDrop.IsCompleted, TimeSpan.FromSeconds(3));
            failedDrop.GetAwaiter().GetResult();
            if (workspace.ComparisonCount != 1 || initial.IsReady)
                throw new InvalidOperationException("두 파일 중 하나가 실패했는데 빈 비교 탭이 변경되었습니다.");
            var firstDrop = workspace.OpenDroppedFilesAsync([leftPath, rightPath, ignoredPath]);
            PumpDispatcherUntil(() => firstDrop.IsCompleted, TimeSpan.FromSeconds(3));
            firstDrop.GetAwaiter().GetResult();
            if (workspace.ComparisonCount != 1 || !initial.IsReady)
                throw new InvalidOperationException("두 파일 드롭이 빈 탭을 재사용하거나 빈 파일을 준비된 소스로 처리하지 못했습니다.");

            var secondDrop = workspace.OpenDroppedFilesAsync([leftPath, rightPath]);
            PumpDispatcherUntil(() => secondDrop.IsCompleted, TimeSpan.FromSeconds(3));
            secondDrop.GetAwaiter().GetResult();
            if (workspace.ComparisonCount != 2)
                throw new InvalidOperationException("내용이 있는 비교에서 두 파일 드롭이 새 Merge 탭을 만들지 않았습니다.");
            workspace.OpenEmptyTab(false);
            if (workspace.ComparisonCount != 3)
                throw new InvalidOperationException("Merge 탭 추가가 독립 탭을 만들지 않았습니다.");
        }
        finally
        {
            workspace.Close();
            Directory.Delete(directory, true);
        }
        Console.WriteLine("PASS Diff workspace blank-tab reuse, empty file readiness, and two-file drop");
    }

    private static void PumpDispatcherUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.Elapsed > timeout)
                throw new TimeoutException("Diff 창 비교가 제한 시간 안에 완료되지 않았습니다.");
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(10),
                System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => frame.Continue = false,
                System.Windows.Threading.Dispatcher.CurrentDispatcher);
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    private static void VerifySettingsModels()
    {
        var condition = new ConditionGroup(ConditionOperator.All,
        [
            new TextCondition(TextConditionKind.Contains, "AAA"),
            new ConditionGroup(ConditionOperator.Any,
            [
                new TextCondition(TextConditionKind.Contains, "BBB"),
                new TextCondition(TextConditionKind.DoesNotContain, "CC")
            ])
        ]);
        var savedCondition = SavedConditionMapper.FromCore(condition);
        var restored = SavedConditionMapper.ToCore(savedCondition);
        var leftState = new SearchInputState { Mode = SavedSearchMode.Advanced, Condition = savedCondition };
        var rightState = new SearchInputState { Mode = SavedSearchMode.Advanced, Condition = SavedConditionMapper.FromCore(restored) };
        if (!SavedSearchHistory.HasSameCriteria(leftState, rightState)) throw new InvalidOperationException("저장 검색 조건이 손실 없이 왕복되지 않았습니다.");

        var history = new List<SavedSearch>();
        for (var index = 0; index < 25; index++)
        {
            SavedSearchHistory.AddOrMoveToFront(history, new SavedSearch
            {
                Summary = $"검색 {index}",
                Search = new SearchInputState { SimpleAllTerms = [$"value-{index}"], Condition = SavedConditionMapper.FromCore(new TextCondition(TextConditionKind.Contains, $"value-{index}")) }
            });
        }
        if (history.Count != 20 || history[0].Summary != "검색 24") throw new InvalidOperationException("최근 검색 20개 제한이 올바르지 않습니다.");
        SavedSearchHistory.AddOrMoveToFront(history, history[^1]);
        if (history.Count != 20 || history[0].Summary != "검색 5") throw new InvalidOperationException("최근 검색 중복 이동이 올바르지 않습니다.");

        var legacyAdvanced = new SearchInputState
        {
            Mode = SavedSearchMode.Advanced,
            Options = new SavedSearchOptions { MatchCase = true, WholeWord = true, ContextLines = 2 },
            Condition = new SavedConditionNode
            {
                NodeType = SavedConditionNodeType.Group,
                Operator = SavedConditionOperator.All,
                Children =
                [
                    SavedConditionMapper.FromCore(new TextCondition(TextConditionKind.Contains, "AAA")),
                    new SavedConditionNode
                    {
                        NodeType = SavedConditionNodeType.Group,
                        Operator = SavedConditionOperator.Any,
                        Children =
                        [
                            SavedConditionMapper.FromCore(new TextCondition(TextConditionKind.Contains, "BBB")),
                            SavedConditionMapper.FromCore(new TextCondition(TextConditionKind.Contains, "CCC"))
                        ]
                    },
                    SavedConditionMapper.FromCore(new TextCondition(TextConditionKind.DoesNotContain, "제외"))
                ]
            }
        };
        if (!LegacySearchMigration.TryConvertAdvancedToSimple(legacyAdvanced, out var migrated) ||
            migrated.Mode != SavedSearchMode.Simple || migrated.SimpleAllTerms is not ["AAA"] ||
            migrated.SimpleAnyTerms is not ["BBB", "CCC"] || migrated.SimpleExcludeTerms is not ["제외"] ||
            !migrated.Options.MatchCase || !migrated.Options.WholeWord || migrated.Options.ContextLines != 2)
            throw new InvalidOperationException("표현 가능한 구버전 고급 조건을 간편 조건으로 변환하지 못했습니다.");

        legacyAdvanced.Condition.Children[1].Children.Add(
            SavedConditionMapper.FromCore(new TextCondition(TextConditionKind.DoesNotContain, "Any 제외")));
        if (LegacySearchMigration.TryConvertAdvancedToSimple(legacyAdvanced, out _))
            throw new InvalidOperationException("간편 조건으로 표현할 수 없는 고급 조건을 허용했습니다.");

        var firstSimple = SearchInputState.CreateSimple(["동일"], [], [], new SavedSearchOptions { ContextLines = 1 });
        var secondSimple = SearchInputState.CreateSimple(["동일"], [], [], new SavedSearchOptions { ContextLines = 1 });
        secondSimple.Condition = new SavedConditionNode();
        if (!SavedSearchHistory.HasSameCriteria(firstSimple, secondSimple))
            throw new InvalidOperationException("간편 검색 중복 비교가 legacy 조건 DTO에 의존합니다.");

        Console.WriteLine("PASS saved condition round-trip, v1.4 legacy migration, and recent search history");
    }

    private static void VerifyMacroIntegration()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MyTextEditor-macros-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = new MacroStore(Path.Combine(directory, "macros.json"));
        var macro = new MacroDefinition
        {
            Name = "검색 후 가공",
            Steps =
            [
                new() { Operation = MacroOperation.Search, AllTerms = ["AAA"] },
                new() { Operation = MacroOperation.Replace, Target = MacroTarget.MatchedLines, Value = "old", Replacement = "new" },
                new() { Operation = MacroOperation.AddPrefix, Target = MacroTarget.MatchedLines, Value = "> " }
            ]
        };
        var host = new ScintillaEditorHost();
        var original = "AAA old\r\n다른 줄 😀\r\n";
        host.LoadUtf8(Encoding.UTF8.GetBytes(original));
        try
        {
            store.Save([macro]);
            var restored = store.Load().Single();
            if (restored.Id != macro.Id || restored.Steps.Count != 3)
                throw new InvalidOperationException("매크로 저장과 복원이 설정을 보존하지 못했습니다.");
            var result = new TextMacroRunner().Run(original, "\r\n", restored);
            host.ReplaceAll(result.Text);
            if (host.GetText() != "> AAA new\r\n다른 줄 😀\r\n")
                throw new InvalidOperationException("매크로 통합 결과가 올바르지 않습니다.");
            host.Undo();
            if (host.GetText() != original) throw new InvalidOperationException("매크로 단일 Undo 실패");
            host.Redo();
            if (host.GetText() != result.Text) throw new InvalidOperationException("매크로 Redo 실패");
            var window = new MacroWindow(new MacroWindowCallbacks
            {
                GetCurrentDocument = () => new MacroDocumentSnapshot(Guid.Empty, 0, original, "\r\n", "test"),
                ApplyResult = (_, _, _) => false
            }, store) { ShowInTaskbar = false };
            window.Show();
            window.UpdateLayout();
            var execute = typeof(MacroWindow).GetMethod("ExecuteAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var execution = (Task)execute.Invoke(window, [false])!;
            PumpDispatcherUntil(() => execution.IsCompleted, TimeSpan.FromSeconds(10));
            execution.GetAwaiter().GetResult();
            var snapshotField = typeof(MacroWindow).GetField("_snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var resultField = typeof(MacroWindow).GetField("_result", BindingFlags.Instance | BindingFlags.NonPublic)!;
            if (snapshotField.GetValue(window) == null || (string?)resultField.GetValue(window) != result.Text)
                throw new InvalidOperationException("매크로 미리보기 실행 실패");
            typeof(MacroWindow).GetMethod("LoadDraft", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [macro]);
            if (snapshotField.GetValue(window) != null || resultField.GetValue(window) != null)
                throw new InvalidOperationException("매크로 전환 후 이전 문서 참조가 남았습니다.");
            if (!window.PrepareClose()) throw new InvalidOperationException("변경하지 않은 매크로 창 종료 실패");
            window.Close();
            File.WriteAllText(Path.Combine(directory, "macros.json"), "{broken-json");
            try { store.Load(); throw new InvalidOperationException("손상된 매크로 파일이 허용되었습니다."); }
            catch (System.Text.Json.JsonException) { }
            Console.WriteLine("PASS macro store, window lifecycle, and multi-step single Undo/Redo");
        }
        finally
        {
            host.ReleaseResources();
            Directory.Delete(directory, true);
        }
    }

    private static void EnsureFixture(string path)
    {
        if (File.Exists(path) && new FileInfo(path).Length >= TargetCharacters) return;
        var line = Encoding.UTF8.GetBytes("2026-09-08 INFO AAA BBB 요청 처리 완료 한글 log entry 0123456789\r\n");
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024);
        var written = 0L;
        while (written < TargetCharacters) { stream.Write(line); written += line.Length; }
    }
}
