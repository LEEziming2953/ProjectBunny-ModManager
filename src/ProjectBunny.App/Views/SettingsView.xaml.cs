using System.Windows;
using System.Windows.Controls;

namespace ProjectBunny.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private async void InstalledModsDirBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.SettingsViewModel vm)
        {
            await vm.CommitInstalledModsDirectoryAsync();
        }
    }
}
