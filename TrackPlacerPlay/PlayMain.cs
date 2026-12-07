using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using TrackPlacer.Data;
using TrackPlacer.Multiplayer;
using TrackPlacer.World;
using UnityEngine;
using UnityModManagerNet;

namespace TrackPlacer
{
	/// <summary>Nur die zwei Einstellungen, die der gemeinsame Kern benötigt.</summary>
	public sealed class RuntimeSettings
	{
		public bool editMode = false;
		public string coverMaterial = "";
	}

	/// <summary>
	/// Track Placer Play: lädt alle installierten Szenen-Mods (exportierte Umbauten, nur Daten) und baut sie in die
	/// Welt. Kein Funkgerät-Menü, keine Editor-Funktionen. Szenen verschiedener Autoren werden zusammengeführt.
	/// Eine Szenen-Mod erkennt Play an der Datei map_manifest.json (format "TrackPlacerMap") in ihrem Mod-Ordner.
	/// </summary>
	public static class Main
	{
		public static UnityModManager.ModEntry Mod = null!;
		public static RuntimeSettings Settings = new RuntimeSettings();
		/// <summary>Gespeicherte Einstellungen der Play-Mod (Kamera-Ausgleich, Debug).</summary>
		public static PlaySettings Prefs = new PlaySettings();
		private static PlayBootstrap? s_bootstrap;
		private static readonly List<(string id, string name, string author, int tracks, int clones)> s_scenes = new List<(string, string, string, int, int)>();
		private static string s_status = "";
		private const string EditorId = "TrackPlacer";

		public static void Log(string message) => Mod?.Logger.Log(message);

		public static bool Load(UnityModManager.ModEntry modEntry)
		{
			Mod = modEntry;
			try { Prefs = UnityModManager.ModSettings.Load<PlaySettings>(modEntry) ?? new PlaySettings(); }
			catch (Exception e) { Log("Einstellungen nicht lesbar, nutze Standard: " + e.Message); Prefs = new PlaySettings(); }
			PlayLoc.LoadFrom(modEntry.Path);
			Prefs.Apply();
			TooltipOverlay.Patch(new Harmony("TrackPlacerPlay.Tooltips"));
			modEntry.OnGUI = OnGUI;
			modEntry.OnSaveGUI = e => Prefs.Save(e);

			// Editor aktiv → Play bleibt passiv, sonst würden Editor und Szenen dieselben Gleise doppelt eintragen
			var editor = UnityModManager.FindMod(EditorId);
			if (editor != null && editor.Enabled)
			{
				s_status = PlayLoc.T("status.editor");
				Log(s_status);
				return true;
			}

			if (s_bootstrap == null)
			{
				MeshMaterialPatch.Apply();
				SaveLoadPatch.Apply();
				VanillaRemover.PatchGame();
				SignalsCompat.Apply(); // DV Signals: Weichen mit freien Enden überspringen statt Absturz beim Laden
				CameraLevelFix.Ensure(); // Kamera in Überhöhungen gerade halten (bis 15°)
				ObjectDisabler.StartRunner();
				TerrainShaper.Hook(); // Gelände schon beim Laden jeder Kachel anpassen
				var go = new GameObject("[TrackPlacer Play] Bootstrap");
				UnityEngine.Object.DontDestroyOnLoad(go);
				s_bootstrap = go.AddComponent<PlayBootstrap>();
			}
			return true;
		}

		/// <summary>
		/// Alle aktiven Szenen-Mods einsammeln und zusammenführen (nach dem Laden aller Mods, vor der ersten Spielwelt).
		/// Reihenfolge fest nach Mod-Id – die Gleisreihenfolge bestimmt die im Spielstand gespeicherten Gleis-Indizes.
		/// </summary>
		internal static void LoadAllScenes()
		{
			s_scenes.Clear();
			var found = new List<(string id, string path, string name, string author)>();
			foreach (var e in UnityModManager.modEntries)
			{
				if (e == null || !e.Enabled || string.IsNullOrEmpty(e.Path)) continue;
				string manifest = Path.Combine(e.Path, "map_manifest.json");
				string layout = Path.Combine(e.Path, "layout.json");
				if (!File.Exists(manifest) || !File.Exists(layout)) continue;
				try
				{
					var m = JObject.Parse(File.ReadAllText(manifest));
					if ((string?)m["format"] != "TrackPlacerMap") continue;
				}
				catch (Exception ex) { Log($"Szene {e.Info.Id}: map_manifest.json unlesbar ({ex.Message})"); continue; }
				if (!string.IsNullOrEmpty(e.Info.AssemblyName))
				{
					Log($"Szene {e.Info.Id} ist ein alter Export mit eigener DLL – bitte mit dem aktuellen Editor neu exportieren. Übersprungen.");
					continue;
				}
				found.Add((e.Info.Id, layout, e.Info.DisplayName ?? e.Info.Id, e.Info.Author ?? ""));
			}
			found = found.OrderBy(f => f.id, StringComparer.Ordinal).ToList();
			if (found.Count == 0) { s_status = PlayLoc.T("status.none"); Log(s_status); return; }

			bool first = true;
			foreach (var f in found)
			{
				int t0 = first ? 0 : LayoutStore.Layout.tracks.Count, c0 = first ? 0 : LayoutStore.Layout.clones.Count;
				if (first) { LayoutStore.InitFile(f.path, readOnly: true); first = false; }
				else LayoutStore.MergeFile(f.path);
				s_scenes.Add((f.id, f.name, f.author, LayoutStore.Layout.tracks.Count - t0, LayoutStore.Layout.clones.Count - c0));
				// Gelände: fertig berechnete Höhen der Szene (einmal lesen, beim Laden der Kacheln nur einsetzen)
				TerrainShaper.LoadFileCache(Path.Combine(Path.GetDirectoryName(f.path) ?? "", TerrainShaper.CacheFileName));
			}
			s_status = PlayLoc.T("status.loaded", found.Count, LayoutStore.Layout.tracks.Count, LayoutStore.Layout.switches.Count, LayoutStore.Layout.clones.Count, LayoutStore.Layout.removedVanilla.Count);
			Log(s_status + " (" + string.Join(", ", found.Select(f => f.id)) + ")");
		}

		/// <summary>Kurzliste der geladenen Szenen für den Multiplayer-Abgleich.</summary>
		internal static string SceneSummary() => s_scenes.Count == 0 ? "-" : string.Join(", ", s_scenes.Select(s => s.id));

		private static void OnGUI(UnityModManager.ModEntry entry) => Prefs.Draw(s_status, s_scenes);
	}

	/// <summary>Ersetzt das Funkgerät-Ready-Ereignis: erkennt jede neue Spielwelt und startet einmal den Aufbau.</summary>
	internal sealed class PlayBootstrap : MonoBehaviour
	{
		private int worldId;

		private IEnumerator Start()
		{
			// Ein Frame nach dem Laden aller Mods: jetzt sind alle Szenen-Mods bekannt
			yield return null;
			try { Main.LoadAllScenes(); } catch (Exception e) { Main.Log("Szenen laden fehlgeschlagen: " + e); }
			// Multiplayer (optional): Szenen-Abgleich mit dem Host und Weichen-Sync. Ohne Multiplayer passiert nichts.
			MpCompat.Localize = PlayLoc.T;
			MpCompat.SceneSummary = Main.SceneSummary();
			MpCompat.Init(registerCompatibility: true);
			while (true)
			{
				try
				{
					var registry = GameAccess.Registry;
					if (GameAccess.TracksReady && registry != null && registry.GetInstanceID() != worldId)
					{
						worldId = registry.GetInstanceID();
						TrackBuilder.EnsureWorld();
						new GameObject("[TrackPlacer Play] WorldLoader").AddComponent<WorldLoader>();
						VegetationBuilder.BuildSavedWhenReady();
					}
				}
				catch (Exception e) { Main.Log("Weltstart fehlgeschlagen: " + e); }
				yield return new WaitForSecondsRealtime(0.5f);
			}
		}
	}
}
