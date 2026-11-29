using System.Windows.Controls;
using PowerBaer.UI.ViewModels;

namespace PowerBaer.UI.Views;

public partial class CoolingView : UserControl
{
    public CoolingView()
    {
        InitializeComponent();
        // Beim Öffnen der Seite nachsehen, ob PawnIO inzwischen installiert oder entfernt wurde.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && DataContext is MainViewModel model) _ = model.RefreshPawnIoAsync();
        };
        Loaded += (_, _) =>
        {
            if (DataContext is MainViewModel model) _ = model.RefreshPawnIoAsync();
        };
    }
}
