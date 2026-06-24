using TalkBuddy.Backends;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

public class ModelManager
{
    private ILLMBackend _backend;
    private readonly List<ModelInfo> _models = [];

    public IReadOnlyList<ModelInfo> Models => _models;
    public ModelInfo? Active { get; private set; }

    public ModelManager(ILLMBackend backend) => _backend = backend;

    public void SetBackend(ILLMBackend backend)
    {
        _backend = backend;
        _models.Clear();
        Active = null;
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        _models.Clear();
        var list = await _backend.ListModelsAsync(ct);
        _models.AddRange(list);
        if (Active is null || !_models.Contains(Active))
            Active = _models.FirstOrDefault();
    }

    public void SetActive(ModelInfo model) => Active = model;

    public bool SupportsListing => _backend.SupportsModelListing;
}
