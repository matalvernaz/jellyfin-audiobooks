namespace Jellyfin.Database.Implementations.MatchCriteria;

/// <summary>
/// Matches folders containing descendants with an audio-described track.
/// </summary>
public sealed record HasAudioDescription : FolderMatchCriteria;
