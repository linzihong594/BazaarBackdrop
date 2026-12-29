namespace BazaarBackdrop.Core;

public sealed class LobbyState
{
    private int? _match;
    private float _next;
    public bool InMatch => _match.HasValue;

    public void EnterMatch(int sceneHandle) => _match = sceneHandle;

    public void Returned(int? unloadedHandle = null)
    {
        if (unloadedHandle.HasValue && unloadedHandle != _match) return;
        _match = null;
        _next = 0;
    }

    public bool Probe(float now)
    {
        if (InMatch || now < _next) return false;
        _next = now + .5f;
        return true;
    }
}
