using Microsoft.Extensions.Logging;
using MPHEditor.Services;
using MPHEditor.ViewModels;

namespace MPHEditor.Pages;

public partial class EditPage : ContentPage
{
    private readonly EditViewModel _viewModel;
    private readonly ILogger<EditPage> _logger;
    private readonly PlayerViewModel _playerViewModel;
    private readonly ISequencePlayerService _sequencePlayerService;
    private readonly IBleService _bleService;

    public EditPage(EditViewModel viewModel,

        ILogger<EditPage> logger,
        PlayerViewModel playerViewModel,
        ISequencePlayerService sequencePlayerService,
        IBleService bleService)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _logger = logger;
        _playerViewModel = playerViewModel;
        _sequencePlayerService = sequencePlayerService;
        _bleService = bleService;
        BindingContext = viewModel;
        _logger.LogInformation("EditPage created successfully");
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _logger.LogInformation("EditPage OnAppearing: Setting editor mode");
        try
        {
            await _bleService.SetModeAsync(BleMode.Editor);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set editor mode");
        }

        await _viewModel.LoadGlobalBrightnessAsync();
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();

        _logger.LogInformation("EditPage OnDisappearing: CanSave={CanSave}, IsModified={IsModified}, Sequence={HasSequence}",
            _viewModel.CanSave,
            _viewModel.MphSequence?.IsModified,
            _viewModel.Sequence is not null);

        _logger.LogInformation("EditPage OnDisappearing: Stopping playback");
        try
        {
            // Make sure to wait for the stop task to complete fully
            await _playerViewModel.StopPlayerAsync();
            _logger.LogInformation("Stopped player before leaving page");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error stopping playback");
        }

        if (!_viewModel.CanSave)
        {
            _logger.LogInformation("No unsaved changes, leaving EditPage without prompt");
            return;
        }

        try
        {
            bool save = await Shell.Current.DisplayAlertAsync(
                "Unsaved Changes",
                "The sequence has been modified. Do you want to save before leaving?",
                "Save",
                "Discard");

            _logger.LogInformation("EditPage save prompt result: {Save}", save);
            if (save)
            {
                await _viewModel.SaveSequenceCommand.ExecuteAsync(null);
            }
            else
            {
                await _viewModel.ReloadOriginalSequenceCommand.ExecuteAsync(null);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error showing save prompt on EditPage");
        }

        // Clear the current sequence so the next EditPage appearance forces a full reload.
        _viewModel.MphSequence = null;
    }

    private void SequenceVersionEntry_Unfocused(object sender, FocusEventArgs e)
    {
        if (BindingContext is EditViewModel viewModel && viewModel.MphSequence != null)
        {
            viewModel.MphSequence.IsModified = true;
            _logger.LogInformation("Sequence version changed");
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
