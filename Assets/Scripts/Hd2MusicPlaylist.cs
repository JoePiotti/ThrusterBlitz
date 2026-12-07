using UnityEngine;

/// <summary>
/// Background music for one or more maps: the scenes it plays in and the tracks it can
/// pick from. Tracks are references to the clips in Assets/Music/Tracks, so a track shared
/// by several maps is stored once. Playlists live in Resources/Music; Hd2Music picks the
/// one that lists the loaded scene.
/// </summary>
[CreateAssetMenu(menuName = "HD2/Music Playlist", fileName = "Playlist")]
public class Hd2MusicPlaylist : ScriptableObject
{
    [Tooltip("Scene names (e.g. PayloadRace) this playlist plays in.")]
    public string[] scenes;
    public AudioClip[] tracks;
}
