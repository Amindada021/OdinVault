using System.Windows;using OdinVault.Manager.Wpf.ViewModels;namespace OdinVault.Manager.Wpf.Views;public partial class MobileView:System.Windows.Controls.UserControl{public MobileView(){InitializeComponent();Loaded+=(_,_)=>{if(DataContext is MobileViewModel m)
{
    try { ApiKeyPassword.Password=m.ApiKey; }
    catch(Exception ex) { HideApiKey(); System.Windows.MessageBox.Show(ex.Message, "OdinVault"); }
}};}void ShowKey_Checked(object s,RoutedEventArgs e){var show=(s as System.Windows.Controls.CheckBox)?.IsChecked==true;ApiKeyVisible.Visibility=show?Visibility.Visible:Visibility.Collapsed;ApiKeyPassword.Visibility=show?Visibility.Collapsed:Visibility.Visible;}
    internal void HideApiKey() => ShowApiKey.IsChecked = false;

    void CopyKey_Click(object s, RoutedEventArgs e)
    {
        if (DataContext is not MobileViewModel m) return;
        try
        {
            var key = m.ApiKey;
            if (string.IsNullOrWhiteSpace(key)) return;
            var data = new System.Windows.DataObject();
            data.SetText(key);
            using var marker = new System.IO.MemoryStream(new byte[4]);
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", marker, false);
            System.Windows.Clipboard.SetDataObject(data, true);
            System.Windows.MessageBox.Show("کلید API کپی شد.", "OdinVault");
        }
        catch (Exception)
        {
            System.Windows.MessageBox.Show("کپی نشد. دوباره تلاش کنید.", "OdinVault");
        }
    }

    void Save_Click(object s,RoutedEventArgs e){if(DataContext is MobileViewModel m)try{m.Save();}catch(Exception x){System.Windows.MessageBox.Show(x.Message,"OdinVault");}}async void Agent_Click(object s,RoutedEventArgs e){if(DataContext is MobileViewModel m)await m.TestAgentAsync();}async void Port_Click(object s,RoutedEventArgs e){if(DataContext is MobileViewModel m)await m.TestPortAsync();}}