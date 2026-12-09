using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TalkBuddy.Views;

public partial class ToolConfirmDialog : Window
{
    private static readonly Dictionary<string, string> _toolDescriptions = new()
    {
        ["write_file"]       = "The model wants to write (create or overwrite) a file.",
        ["append_file"]      = "The model wants to append content to an existing file.",
        ["create_directory"] = "The model wants to create a new directory.",
        ["open_file"]        = "The model wants to open this file with your default application.",
        ["delete_file"]      = "The model wants to move this file to the Recycle Bin.",
        ["edit_file"]        = "The model wants to change part of this file.",
        ["move_file"]        = "The model wants to move this file.",
        ["rename_file"]      = "The model wants to rename this file.",
        ["copy_file"]        = "The model wants to copy this file.",
    };

    /// <param name="caution">Shown above the details when the model read outside text first (ToolTiering.Caution).</param>
    public ToolConfirmDialog(string toolName, string path, string contentPreview, string? caution = null)
    {
        InitializeComponent();

        Title              = toolName == "open_file" ? "Confirm File Open" : "Confirm File Write";
        ToolNameLabel.Text = toolName;
        DescLabel.Text     = _toolDescriptions.GetValueOrDefault(toolName,
            $"The model wants to run: {toolName}");
        PathLabel.Text     = path;
        CautionText.Text   = caution ?? "";
        CautionBorder.IsVisible = !string.IsNullOrEmpty(caution);

        var hasPreview = !string.IsNullOrEmpty(contentPreview);
        PreviewHeader.IsVisible = hasPreview;
        PreviewBorder.IsVisible = hasPreview;

        if (hasPreview)
        {
            const int maxChars = 2_000;
            PreviewText.Text = contentPreview.Length > maxChars
                ? contentPreview[..maxChars] + $"\n…[{contentPreview.Length:N0} chars total]"
                : contentPreview;
        }
    }

    private void AllowBtn_Click(object? sender, RoutedEventArgs e) => Close(true);
    private void CancelBtn_Click(object? sender, RoutedEventArgs e) => Close(false);
}
