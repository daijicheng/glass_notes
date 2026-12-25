using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;

namespace GlassNote.Views;

public partial class ImageLightboxWindow : Window
{
    private Image PreviewImage = null!;

    public ImageLightboxWindow()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        PreviewImage = this.FindControl<Image>(nameof(PreviewImage))!;
    }

    public ImageLightboxWindow(Bitmap bitmap) : this()
    {
        PreviewImage.Source = bitmap;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }

    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source == this) Close();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
