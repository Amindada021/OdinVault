using System.Windows;
using OdinVault.Manager.Wpf.ViewModels;

namespace OdinVault.Manager.Wpf.Views;

public partial class BackupsView : System.Windows.Controls.UserControl
{
    public BackupsView() { InitializeComponent(); }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BackupRow { CanDownload: true } row }
            && DataContext is BackupsViewModel model)
            await model.DownloadAsync(row);
    }
}
