using System.Diagnostics;
using System.IO;
using System.Windows;
using Exhibit.App.Capture;
using Exhibit.App.Preferences;
namespace Exhibit.App;
public partial class SettingsWindow : Window
{
    private bool _restoringScope, _restoringSharpAlbum;
    internal void PrepareScanReview() => Groups.SelectedIndex=2;
    internal void PrepareGroupReview(int group)=>Groups.SelectedIndex=group;
    public SettingsWindow()
    {
        InitializeComponent(); StoragePath.Text = CaptureStore.Folder; StartupScope.SelectedIndex = (int)AlbumStartupSettings.Load();
        SharpAlbumToggle.IsChecked=PresentationSettings.Current.SharpAlbumThumbnails;
        var version=typeof(SettingsWindow).Assembly.GetName().Version;
        AboutVersion.Text=version is null?"Wangshu View":$"Wangshu View · {version.Major}.{version.Minor}.{version.Build}";
        Closing += (_,_) => { ScanningSection.FlushPending();AppearanceSection.FlushPending();CameraDefaults.FlushParameters(); };
        KeyDown += (_,e) => { if(e.Key==System.Windows.Input.Key.Escape){e.Handled=true;Close();} };
    }
    private void GroupChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (StorageSection is null || AlbumSection is null || ScanningSection is null || CameraSection is null || AppearanceSection is null || AboutSection is null) return;
        StorageSection.Visibility = Groups.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        AlbumSection.Visibility = Groups.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        ScanningSection.Visibility = Groups.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        CameraSection.Visibility = Groups.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        AppearanceSection.Visibility = Groups.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
        if (Groups.SelectedIndex == 5) HelperSection.Content ??= new Assistant.AssistantSettingsView();
        HelperSection.Visibility = Groups.SelectedIndex == 5 ? Visibility.Visible : Visibility.Collapsed;
        AboutSection.Visibility = Groups.SelectedIndex == 6 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void ScopeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _restoringScope || StartupScope.SelectedIndex < 0) return;
        try { AlbumStartupSettings.Save((AlbumStartupScope)StartupScope.SelectedIndex); }
        catch (Exception error) { MessageBox.Show(this, "未保存相册设置：" + error.Message); _restoringScope = true; try { StartupScope.SelectedIndex = (int)AlbumStartupSettings.Load(); } finally { _restoringScope = false; } }
    }
    private void SharpAlbumChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _restoringSharpAlbum) return;
        try { PresentationSettings.Save(PresentationSettings.Current with { SharpAlbumThumbnails=SharpAlbumToggle.IsChecked==true }); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _restoringSharpAlbum=true;
            try { SharpAlbumToggle.IsChecked=PresentationSettings.Current.SharpAlbumThumbnails; }
            finally { _restoringSharpAlbum=false; }
            MessageBox.Show(this,"高清缩略图设置未保存："+error.Message);
        }
    }
    private void OpenDiagnostics(object sender,RoutedEventArgs e)
    {
        try{var folder=Path.Combine(AppContext.BaseDirectory,"data","diagnostics");Directory.CreateDirectory(folder);Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});}
        catch(Exception error){MessageBox.Show(this,"无法打开诊断目录："+error.Message);}
    }
    private void Done(object sender, RoutedEventArgs e) => Close();
    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "选择照片保存位置" };
        if (picker.ShowDialog(this) != true) return;
        try { StorageSettings.SetFolder(picker.FolderName); StoragePath.Text = CaptureStore.Folder; }
        catch (Exception error) { MessageBox.Show(this, "保存位置未更改：" + error.Message, "存储"); }
    }
    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(CaptureStore.Folder); Process.Start(new ProcessStartInfo(CaptureStore.Folder) { UseShellExecute = true }); }
        catch (Exception error) { MessageBox.Show(this, "无法打开文件夹：" + error.Message, "存储"); }
    }
}
