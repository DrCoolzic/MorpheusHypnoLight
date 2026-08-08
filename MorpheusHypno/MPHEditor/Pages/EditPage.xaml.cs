using MPHEditor.ViewModels;

namespace MPHEditor.Pages;

public partial class EditPage : ContentPage
{
    public EditPage(EditViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
