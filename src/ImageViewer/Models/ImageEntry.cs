using System.IO;

namespace ImageViewer.Models;

public sealed record ImageEntry(string Path) : System.ComponentModel.INotifyPropertyChanged
{
    private bool isSelected;
    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (isSelected == value) return;
            isSelected = value;
            PropertyChanged?.Invoke(this, new(nameof(IsSelected)));
        }
    }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    // Selection and UI subscriptions are not part of file identity.
    public bool Equals(ImageEntry? other) =>
        other is not null && StringComparer.OrdinalIgnoreCase.Equals(Path, other.Path);
    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Path);
    public string Name => System.IO.Path.GetFileName(Path);
    public bool IsVideo => Services.FolderService.IsVideo(Path);
    public string DisplayName => IsVideo ? $"▶ {Name}" : Name;
}
