namespace TrackPlacerPlay.Multiplayer
{
	/// <summary>
	/// Einstieg der Multiplayer-DLL von TrackPlacerPlay. TrackPlacerPlay.dll lädt sie nur, wenn die Multiplayer-Mod
	/// aktiv ist, und ruft per Reflection Entry.Init() auf. Brücke und Pakete teilt sie sich mit dem Editor.
	/// </summary>
	public static class Entry
	{
		public static void Init() => TrackPlacer.Multiplayer.MpCompat.Register(new TrackPlacer.Multiplayer.MpBridge());
	}
}
