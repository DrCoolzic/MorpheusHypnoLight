using MPHEditor.ViewModels;

namespace MPHEditor.Pages;

/// <summary>
/// Settings page showing the application version, the connected device's firmware version,
/// and configurable application settings such as the display language.
/// </summary>
public partial class SettingsPage : ContentPage
{
    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (BindingContext is SettingsViewModel viewModel)
        {
            await viewModel.LoadLanguageAsync();
            await viewModel.LoadFirmwareVersionAsync();
        }
    }
}
