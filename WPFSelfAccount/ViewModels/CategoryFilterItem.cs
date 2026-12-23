using CommunityToolkit.Mvvm.ComponentModel;

namespace AvaSlefAccount.ViewModels;

public partial class CategoryFilterItem : ObservableObject
{
    public CategoryFilterItem(string name, string displayName, int count)
    {
        Name = name;
        DisplayName = displayName;
        Count = count;
    }

    public string Name { get; }
    public string DisplayName { get; }

    [ObservableProperty]
    private int _count;
}
