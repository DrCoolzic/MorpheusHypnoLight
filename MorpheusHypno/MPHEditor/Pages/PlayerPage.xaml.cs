using Microsoft.Extensions.Logging;
using MPHEditor.Services;
using MPHEditor.ViewModels;

namespace MPHEditor.Pages;

public partial class PlayerPage : ContentPage
{
    private readonly ILogger<PlayerPage> _logger;
    private readonly PlayerViewModel _playerViewModel;
    private readonly ISequencePlayerService _sequencePlayerService;
    private readonly IBleService _bleService;
    private Task? _sliderDragStartedTask;
    private bool _wasPlayingWhenDragStarted;

    public PlayerPage(PlayerViewModel viewModel, ILogger<PlayerPage> logger, ISequencePlayerService sequencePlayerService, IBleService bleService)
    {
        InitializeComponent();
        _logger = logger;
        _playerViewModel = viewModel;
        _sequencePlayerService = sequencePlayerService;
        _bleService = bleService;
        BindingContext = viewModel;
        _logger.LogInformation("PlayerPage created successfully");
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _logger.LogInformation("PlayerPage OnAppearing: Setting player mode");
        try
        {
            await _bleService.SetModeAsync(BleMode.Player);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set player mode");
        }

        await _playerViewModel.LoadGlobalBrightnessAsync();
    }

    private void Slider_DragStarted(object sender, EventArgs e)
    {
        _wasPlayingWhenDragStarted = _playerViewModel.PlayerState == PlayerStateEnum.PLAYING;
        _playerViewModel.DraggingInPlayMode = true;

        if (_wasPlayingWhenDragStarted)
            _sliderDragStartedTask = _sequencePlayerService.PausePlayerAsync();
        else
            _sliderDragStartedTask = Task.CompletedTask;
    }

    private async void Slider_DragCompleted(object sender, EventArgs e)
    {
        if (_sliderDragStartedTask != null)
            await _sliderDragStartedTask;

        var slider = (Slider)sender;

        // Allow position updates again before seeking so the slider reflects the new value.
        _playerViewModel.DraggingInPlayMode = false;

        // Update PlayerCurrentPosition based on slider position
        await _sequencePlayerService.SeekToPositionAsync(slider.Value);

        // If dragging was done in Play mode, resume playback
        if (_wasPlayingWhenDragStarted)
            await _sequencePlayerService.StartPlayerAsync();
    }

    private void OnAudioToggled(object sender, ToggledEventArgs e)
    {
        if (e.Value)
        {
            _playerViewModel.UnmuteAudio();
        }
        else
        {
            _playerViewModel.MuteAudio();
        }
    }

    protected override async void OnDisappearing()
    {
        _logger.LogInformation("PlayerPage OnDisappearing: Stopping playback");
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

        // Clear the current sequence so the next PlayerPage appearance forces a reload.
        _playerViewModel.MphSequence = null;

        // Note: ISequencePlayerService is a shared singleton (registered in MauiProgram.cs),
        // so it must NOT be disposed here - only the current page's session is torn down.
        base.OnDisappearing();
    }
}
