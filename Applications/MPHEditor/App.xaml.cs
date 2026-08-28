using MPHEditor.Services;

namespace MPHEditor;

public partial class App : Application
{
    private readonly IEditorModeService _editorModeService;

    public App(IEditorModeService editorModeService)
    {
        InitializeComponent();
        _editorModeService = editorModeService;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var appShell = new AppShell(_editorModeService);
        var window = new Window(appShell);

#if WINDOWS
        // Fixed window size for the Windows desktop editor.
        // Adjust these constants as needed for the target layout.
        const double windowWidth = 1100.0;
        const double windowHeight = 850.0;
        window.Width = windowWidth;
        window.Height = windowHeight;
        // window.MinimumWidth = windowWidth;
        // window.MaximumWidth = windowWidth;
        // window.MinimumHeight = windowHeight;
        // window.MaximumHeight = windowHeight;
#endif

        window.SizeChanged += (_, _) => _editorModeService.UpdateFromWindowWidth(window.Width);
        _editorModeService.UpdateFromWindowWidth(window.Width);

        return window;
    }
}
