using System.Windows;using OdinVault.Manager.Wpf.ViewModels;namespace OdinVault.Manager.Wpf.Views;public partial class DatabasesView:System.Windows.Controls.UserControl{public DatabasesView(){InitializeComponent();}
    void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DatabaseRow row } ||
            DataContext is not DatabasesViewModel model) return;
        var index = model.Items.IndexOf(row);
        if (index < 0) return;
        try
        {
            var updated = row with { Favorite = OdinVault.WindowsShared.DatabaseFavorites.Toggle(row.Id) ? "★" : "☆" };
            var selected = model.Selected == row;
            model.Items[index] = updated;
            if (selected) model.Selected = updated;
        }
        catch (Exception ex) { System.Windows.MessageBox.Show(ex.Message, "OdinVault"); }
    }

    async void Discover_Click(object s,RoutedEventArgs e){if(DataContext is not DatabasesViewModel vm)return;var d=new DiscoverDatabasesWindow{Owner=Window.GetWindow(this),DataContext=new DiscoverDatabasesViewModel(vm.Client)};d.ShowDialog();await vm.LoadAsync();}async void Add_Click(object s,RoutedEventArgs e){if(DataContext is not DatabasesViewModel vm)return;var d=new DatabaseEditWindow{Owner=Window.GetWindow(this)};if(d.ShowDialog()!=true)return;try{var created=await vm.Client.CreateDatabaseAsync(d.CreateRequest);if(created is not null)await vm.Client.TestDatabaseAsync(created.Id);await vm.LoadAsync();}catch(Exception ex){System.Windows.MessageBox.Show(ex.Message,"OdinVault");}}async void Delete_Click(object s,RoutedEventArgs e){if(DataContext is not DatabasesViewModel vm||vm.Selected is null){System.Windows.MessageBox.Show("ابتدا یک دیتابیس را انتخاب کنید.","OdinVault");return;}var answer=System.Windows.MessageBox.Show($"«{vm.Selected.Name}» از OdinVault حذف شود؟\n\nتنظیمات و تاریخچه OdinVault حذف می‌شود، اما فایل‌های بکاپ موجود روی دیسک نگه داشته می‌شوند.","حذف دیتابیس",MessageBoxButton.YesNo,MessageBoxImage.Warning);if(answer!=MessageBoxResult.Yes)return;try{await vm.Client.DeleteDatabaseAsync(vm.Selected.Id,true,false);await vm.LoadAsync();}catch(Exception ex){System.Windows.MessageBox.Show(ex.Message,"خطای OdinVault",MessageBoxButton.OK,MessageBoxImage.Error);}}async void Edit_Click(object s,RoutedEventArgs e){if(DataContext is not DatabasesViewModel vm||vm.Selected is null){System.Windows.MessageBox.Show("ابتدا یک دیتابیس را انتخاب کنید.","OdinVault");return;}try{var db=await vm.Client.GetDatabaseAsync(vm.Selected.Id);if(db is null)return;var d=new DatabaseEditWindow(db){Owner=Window.GetWindow(this)};if(d.ShowDialog()!=true)return;await vm.Client.UpdateDatabaseAsync(db.Id,d.UpdateRequest);await vm.Client.UpdatePolicyAsync(db.Id,d.PolicyRequest);await vm.LoadAsync();}catch(Exception ex){System.Windows.MessageBox.Show(ex.Message,"OdinVault");}}}