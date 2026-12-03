using System.Collections.Generic;
using UnityEngine;

namespace TrackPlacer.World
{
	/// <summary>
	/// Gemeinsame Bremse für das Nachholen gestreamter Quellen (Klone, abgeschaltete Objekte, Pitstop-Module).
	/// Gesucht wird nur, wenn
	///  • die Stelle in Reichweite des Spielers liegt (weiter weg ist die Kachel ohnehin nicht geladen) und
	///  • seit dem letzten erfolglosen Versuch eine Szene/Kachel geladen wurde (Ereignis statt Dauer-Abfrage).
	/// Wer außer Reichweite übersprungen wurde, gilt nicht als gescheitert und wird beim Näherkommen sofort versucht.
	/// </summary>
	internal static class SourceRetry
	{
		/// <summary>Suchradius um den Spieler (statische Koordinaten).</summary>
		public const float Range = 2000f;

		private static int s_generation;
		private static bool s_hooked;
		private static readonly Dictionary<string, int> s_failedAt = new Dictionary<string, int>();
		// Erster Versuch je Eintrag immer (auch außer Reichweite): Quellen aus Spielvorlagen (Ressourcen/Prefabs)
		// haben keine Weltposition und wären sonst nie in Reichweite.
		private static readonly HashSet<string> s_seen = new HashSet<string>();

		private static Vector3 s_player;
		private static int s_playerFrame = -1;

		private static void Hook()
		{
			if (s_hooked) return;
			s_hooked = true;
			UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) => s_generation++;
			try { DV.TerrainSystem.TerrainGrid.TerrainDataLoaded += (data, coord) => s_generation++; } catch { }
		}

		/// <summary>Spielerposition (statisch); einmal pro Frame ermittelt.</summary>
		private static bool Player(out Vector3 pos)
		{
			if (s_playerFrame != Time.frameCount)
			{
				s_playerFrame = Time.frameCount;
				var cam = Camera.main;
				s_player = cam != null ? cam.transform.position - GameAccess.OriginShift : new Vector3(float.NaN, 0f, 0f);
			}
			pos = s_player;
			return !float.IsNaN(pos.x);
		}

		/// <summary>Lohnt sich jetzt eine Suche nach dem Objekt bei staticPos?</summary>
		public static bool ShouldTry(string key, Vector3 staticPos)
		{
			Hook();
			if (s_seen.Add(key)) return true;
			if (Player(out var p))
			{
				float dx = p.x - staticPos.x, dz = p.z - staticPos.z;
				if (dx * dx + dz * dz > Range * Range) return false; // außer Reichweite: nicht suchen, nicht als Fehlschlag merken
			}
			return !s_failedAt.TryGetValue(key, out int gen) || gen != s_generation;
		}

		/// <summary>Suche blieb erfolglos – erst nach der nächsten geladenen Szene/Kachel wieder versuchen.</summary>
		public static void Failed(string key) => s_failedAt[key] = s_generation;

		public static void Succeeded(string key) => s_failedAt.Remove(key);

		/// <summary>Wurde seit gen eine Szene/Kachel geladen?</summary>
		public static int Generation { get { Hook(); return s_generation; } }

		public static void Reset() { s_failedAt.Clear(); s_seen.Clear(); }
	}
}
