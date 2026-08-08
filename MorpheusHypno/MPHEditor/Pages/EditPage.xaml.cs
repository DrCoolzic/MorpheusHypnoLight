using MPHEditor.ViewModels;

namespace MPHEditor.Pages;

public partial class EditPage : ContentPage
{
    private readonly EditViewModel _viewModel;

    public EditPage(EditViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = viewModel;
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();

        if (!_viewModel.CanSave)
            return;

        bool save = await DisplayAlertAsync(
            "Unsaved Changes",
            "The sequence has been modified. Do you want to save before leaving?",
            "Save",
            "Discard");

        if (save)
        {
            await _viewModel.SaveSequenceCommand.ExecuteAsync(null);
        }
        else
        {
            await _viewModel.ReloadOriginalSequenceCommand.ExecuteAsync(null);
        }
    }

    private void SequenceVersionEntry_Unfocused(object sender, FocusEventArgs e)
    {
        if (BindingContext is EditViewModel viewModel && viewModel.MphSequence != null)
        {
            viewModel.MphSequence.IsModified = true;
        }
    }

    private void StepDurationEntry_Completed(object sender, EventArgs e)
    {
        if (sender is Entry entry && BindingContext is EditViewModel viewModel)
        {
            viewModel.ConfirmStepDurationChangeCommand.Execute(entry.Text);
        }
    }

    private void StepDurationEntry_Unfocused(object sender, FocusEventArgs e)
    {
        if (sender is Entry entry && BindingContext is EditViewModel viewModel)
        {
            viewModel.ConfirmStepDurationChangeCommand.Execute(entry.Text);
        }
    }
}
