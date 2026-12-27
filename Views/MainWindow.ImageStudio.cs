using TalkBuddy.Backends;
using TalkBuddy.Services;
using TalkBuddy.Models;

namespace TalkBuddy.Views;

public partial class MainWindow
{
    private ImageGenWindow? _imageStudio;
    private bool _loadingChatModel;
    private bool StudioIsWorking => _imageStudio?.IsUsingInference == true;
    /// <summary>Nothing is using the model right now: no chat turn, chat-model load, image inference, or soul hello.</summary>
    private bool ModelIsFree => _isIdle && !_loadingChatModel && !StudioIsWorking && !_soulSampleActive && !_videoBusy;
    /// <summary>A chat turn (send, retry, regenerate, edit) may start now.</summary>
    private bool CanStartTurn => ModelIsFree && _modelLoaded && !Documents.IsBusy;

    private void OpenImageStudio()
    {
        if (_imageStudio is not null)
        {
            if (_imageStudio.IsClosed) SetStatus("Image Studio is finishing its current operation. Please wait before reopening it.");
            else _imageStudio.Activate();
            return;
        }
        if (!_chatPainting) _chatPictures?.ReleaseEngine();   // the Lightbox paints with its own engine (never mid-picture)
        var studio = new ImageGenWindow(_settings, _backend as ILocalModelBackend,
            _imgGen ??= new ImageGenService(), chatBusy: () => !_isIdle || _loadingChatModel || _soulSampleActive,
            saveSettings: _saveSettings, reloadSettings: _initializeNormally ? _settings.ReloadFromDisk : () => { });
        _imageStudio = studio;
        studio.OtherGpuWork = LightboxVideoBusyReason;
        studio.OpenVideoStudioRequested = OpenVideoStudio;
        studio.OpenAlbumRequested = () => OpenAlbum();
        studio.AskAboutRequested = AskAboutPicture;
        studio.EnhanceRequested = EnhanceLightboxPromptAsync;
        studio.GetHelperFilesRequested = GetHelperFiles;
        studio.GetHelperFileBesideRequested = (id, forModel, beside) =>
        {
            if (CompanionAvailable) LaunchCompanion("--get", id, "--for", forModel, "--beside", beside);
        };
        studio.CanGetHelperFiles = () => CompanionAvailable;   // asked each time, so Settings changes count
        studio.CheckPictureEngineRequested = family =>
        {
            if (!CompanionAvailable) return;   // Stay completely offline: the helper is never started
            if (string.IsNullOrWhiteSpace(family)) LaunchCompanion("--picture-engine");
            else LaunchCompanion("--picture-engine", "--for", family);
        };
        studio.InferenceStateChanged += () =>
        {
            if (studio.IsClosed && !studio.IsUsingInference && ReferenceEquals(_imageStudio, studio)) _imageStudio = null;
            UpdateChatAvailability();
        };
        studio.Closed += (_, _) =>
        {
            if (studio.IsUsingInference) return; // Keep the busy reservation until native work has stopped.
            if (ReferenceEquals(_imageStudio, studio)) _imageStudio = null;
            UpdateChatAvailability();
        };
        Helpers.ToolWindows.Show(studio, this);
        studio.RefreshChatAvailability();
    }

    private void UpdateChatAvailability()
    {
        bool available = ModelIsFree;
        RefreshSendButton();
        AttachmentArea.SetEditable(available);
        ModelPickerBtn.IsEnabled = available && !_openingModelPicker;
        RefreshModelsBtn.IsEnabled = available;
        ImageGenBtn.IsEnabled = true; // Browsing options never reserves the model or GPU.
        _imageStudio?.RefreshChatAvailability();
        RefreshBubbleActions();
        ApplyPendingSettings();
        if (!_deferFactOffer) FlushFactOffer();
    }

    private void DisposeImageStudioWhenIdle()
    {
        if (_imgGen is not { } service) return;
        if (_imageStudio is not { IsUsingInference: true } studio) { service.Dispose(); return; }
        void DisposeWhenIdle()
        {
            if (studio.IsUsingInference) return;
            studio.InferenceStateChanged -= DisposeWhenIdle;
            service.Dispose();
        }
        studio.InferenceStateChanged += DisposeWhenIdle;
        studio.CancelInference();
    }

    private async Task LoadModelAsync(ModelInfo model, bool preserveConversation = false)
    {
        if (!ModelIsFree) { SetStatus("Wait for the current model operation to finish before loading another model."); return; }
        _loadingChatModel = true;
        UpdateChatAvailability();
        using var card = BeginLoadingCard(model.Id);
        try { await LoadModelCoreAsync(model, preserveConversation); }
        catch (Exception ex)
        {
            _modelLoaded = false;
            SetStatus($"Couldn't load the model: {ex.Message}. Choose a model to continue.");
        }
        finally { _loadingChatModel = false; UpdateChatAvailability(); }
    }
}
