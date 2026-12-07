namespace TrackPlacer.Multiplayer
{
	/// <summary>
	/// Einstieg der Multiplayer-DLL des Editors. TrackPlacer.dll lädt sie nur, wenn die Multiplayer-Mod aktiv ist,
	/// und ruft per Reflection Entry.Init() auf.
	/// </summary>
	public static class Entry
	{
		public static void Init() => MpCompat.Register(new MpBridge());
	}
}
