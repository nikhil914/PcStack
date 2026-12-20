namespace DeskPanel.Agent.Telemetry.Collectors;

public sealed record NowPlayingInfo(string? Title, string? Artist, bool Playing);

/// <summary>The current media session from Windows' system media controls (the same one the volume flyout shows).</summary>
public static class NowPlaying
{
#if WINDOWS
    private static Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager? _manager;

    public static NowPlayingInfo? Read()
    {
        try
        {
            _manager ??= Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager
                .RequestAsync().AsTask().GetAwaiter().GetResult();
            var session = _manager.GetCurrentSession();
            if (session is null)
            {
                return null;
            }

            var properties = session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
            var playing = session.GetPlaybackInfo()?.PlaybackStatus ==
                Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            return new NowPlayingInfo(properties?.Title, properties?.Artist, playing);
        }
        catch (Exception)
        {
            return null;
        }
    }
#else
    public static NowPlayingInfo? Read() => null;
#endif
}
