using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MyTextEditor.Controls;

namespace MyTextEditor;

public partial class MainWindow
{
    private bool _syncingFontSize;

    private void SyncFontSizeInputs()
    {
        _syncingFontSize = true;
        try
        {
            var value = _settings.EditorFontSize.ToString("0");
            FontSizeLabel.Text = value;
            FontSizeCombo.SelectedItem = FontSizeCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Content?.ToString() == value);
            FontSizeCombo.Text = value;
        }
        finally { _syncingFontSize = false; }
    }

    private void OpenFontOptions_Click(object sender, RoutedEventArgs e) => FontOptionsPopup.IsOpen = true;

    private void FontOptions_Opened(object sender, EventArgs e) => FontFamilyCombo.Focus();

    private void FontOptions_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || FontFamilyCombo.IsDropDownOpen || FontSizeCombo.IsDropDownOpen) return;
        FontOptionsPopup.IsOpen = false;
        FontOptionsButton.Focus();
        e.Handled = true;
    }

    private void FontSize_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (IsLoaded && !_syncingFontSize && sender is System.Windows.Controls.ComboBox combo) CommitFontSize(combo);
    }

    private void FontSize_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not System.Windows.Controls.ComboBox combo) return;
        CommitFontSize(combo);
        e.Handled = true;
    }

    private void CommitFontSize(System.Windows.Controls.ComboBox combo)
    {
        if (int.TryParse(combo.Text, out int size) && size is >= 6 and <= 72)
            ApplyEditorFontSize(size);
        else
        {
            SyncFontSizeInputs();
            StatusMessage.Text = "글자 크기는 6~72pt 정수로 입력하세요. 이전 크기를 유지합니다.";
        }
    }

    private void SaveHighlightColor(string color)
    {
        _settings.HighlightColor = color;
        foreach (var document in Documents) document.Editor.HighlightColor = color;
        _diffWorkspaceWindow?.SetHighlightColor(color);
        MarkSettingsDirty();
    }

    private void GoToLine_Click(object sender, RoutedEventArgs e) => ExecuteShortcut(EditorShortcut.GoToLine);
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ExecuteShortcut(EditorShortcut.ZoomIn);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ExecuteShortcut(EditorShortcut.ZoomOut);
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => ExecuteShortcut(EditorShortcut.ZoomReset);
}
