using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using TrackPlacer.World;
using UnityModManagerNet;

namespace TrackPlacer.Multiplayer
{
	/// <summary>
	/// Weiche zur Multiplayer-Mod (AMacro dv-multiplayer).
	///
	/// Der MP-Code liegt in einer eigenen DLL (<c>&lt;Mod-Id&gt;.Multiplayer.dll</c>), die nur geladen wird, wenn die
	/// Multiplayer-Mod aktiv ist. Ohne Multiplayer wird sie nie angefasst und die Mod läuft ganz normal.
	///
	/// Was synchronisiert wird:
	/// • Abgleich beim Beitreten: Host schickt die Kennung seines Gleisplans, Client vergleicht und warnt bei Abweichung
	/// • Stellung der eigenen (TrackPlacer-)Weichen – die Original-Weichen synchronisiert der Multiplayer selbst
	/// Einstellungen gibt es nichts zu übernehmen: die Play-Einstellungen (Kamera, Debug) sind rein lokal.
	/// </summary>
	public static class MpCompat
	{
		private static IMpBridge? s_bridge;
		private static bool s_initialized;
		private static bool s_applyingRemote;

		/// <summary>Kurzliste der geladenen Szenen (setzt die jeweilige Main).</summary>
		public static string SceneSummary = "-";

		/// <summary>Übersetzung (Play: 26 Sprachen über PlayLoc; Editor: DE/EN).</summary>
		public static Func<string, object[], string>? Localize;

		public static bool Present => s_bridge != null;

		public static bool IsClientOnly
		{
			get
			{
				if (s_bridge == null) return false;
				try { return s_bridge.IsClientOnly(); } catch { return false; }
			}
		}

		/// <summary>Einmalig, sobald alle Mods geladen sind.</summary>
		public static void Init(bool registerCompatibility)
		{
			if (s_initialized) return;
			s_initialized = true;

			var mp = UnityModManager.FindMod("Multiplayer");
			if (mp == null || !mp.Enabled || !mp.Active) { Main.Log("Multiplayer available: False"); return; }

			var mod = Main.Mod;
			string id = mod.Info.Id;
			string dll = id + ".Multiplayer.dll";
			string path = Path.Combine(mod.Path, dll);
			if (!File.Exists(path))
			{
				Main.Log($"Multiplayer aktiv, aber {dll} fehlt – keine Synchronisierung");
				return;
			}
			try
			{
				var asm = Assembly.LoadFrom(path);
				asm.GetType(id + ".Multiplayer.Entry", true)!
					.GetMethod("Init", BindingFlags.Public | BindingFlags.Static)!
					.Invoke(null, null);
				if (s_bridge == null) throw new Exception("Multiplayer-DLL hat sich nicht angemeldet");
				s_bridge.Init(id, registerCompatibility);
				Main.Log("Multiplayer available: True – Weichen-Sync und Szenen-Abgleich aktiv");
			}
			catch (Exception e)
			{
				s_bridge = null;
				Main.Log("Multiplayer-Anbindung fehlgeschlagen: " + e);
			}
		}

		/// <summary>Aufruf aus Entry.Init der Multiplayer-DLL.</summary>
		public static void Register(IMpBridge bridge) => s_bridge = bridge;

		/// <summary>Aus JunctionBuilder: eigene Weiche wurde umgestellt.</summary>
		internal static void OnLocalSwitch(string switchId, int branch)
		{
			if (s_bridge == null || s_applyingRemote) return;
			try { s_bridge.SendSwitch(switchId, branch); }
			catch (Exception e) { Main.Log($"MP: Weiche {switchId} nicht gesendet: {e.Message}"); }
		}

		/// <summary>Stellung von außen übernehmen, ohne sie gleich wieder zurückzusenden.</summary>
		internal static void ApplyRemote(Action action)
		{
			s_applyingRemote = true;
			try { action(); }
			finally { s_applyingRemote = false; }
		}

		private static readonly Dictionary<string, (string de, string en)> s_builtIn = new Dictionary<string, (string, string)>
		{
			["mp.mismatch"] = ("TrackPlacer: Deine Szenen passen nicht zu denen des Hosts – Gleise können abweichen, Züge können entgleisen.\nHost: {0}\nDu: {1}",
				"TrackPlacer: your scenes do not match the host's – tracks can differ and trains may derail.\nHost: {0}\nYou: {1}"),
			["mp.mismatch.host"] = ("TrackPlacer: Spieler {0} hat andere Szenen: {1}", "TrackPlacer: player {0} has different scenes: {1}"),
		};

		internal static string Text(string key, params object[] args)
		{
			try
			{
				if (Localize != null) return Localize(key, args);
				string fmt = s_builtIn.TryGetValue(key, out var t) ? Tr.T(t.de, t.en) : key;
				return string.Format(fmt, args);
			}
			catch { return key; }
		}
	}

	/// <summary>Kurzer Hinweis oben im Bild (20 s), z. B. bei abweichenden Szenen. Ohne Multiplayer nie erzeugt.</summary>
	internal sealed class MpNotice : MonoBehaviour
	{
		private static MpNotice? s_instance;
		private readonly List<(string text, float until)> _items = new List<(string, float)>();
		private GUIStyle? _style;

		public static void Show(string text)
		{
			if (s_instance == null)
			{
				var go = new GameObject("[TrackPlacer] MpNotice");
				DontDestroyOnLoad(go);
				s_instance = go.AddComponent<MpNotice>();
			}
			s_instance._items.Add((text, Time.realtimeSinceStartup + 20f));
		}

		private void OnGUI()
		{
			float now = Time.realtimeSinceStartup;
			_items.RemoveAll(i => i.until < now);
			if (_items.Count == 0) return;
			_style ??= new GUIStyle(GUI.skin.box) { wordWrap = true, richText = false };
			float w = Mathf.Min(640f, Screen.width - 40f);
			GUILayout.BeginArea(new Rect((Screen.width - w) / 2f, 20f, w, Screen.height / 2f));
			foreach (var i in _items) GUILayout.Box(i.text, _style, GUILayout.Width(w));
			GUILayout.EndArea();
		}
	}
}
