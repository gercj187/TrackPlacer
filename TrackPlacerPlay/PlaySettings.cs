using System.Globalization;
using TrackPlacer.World;
using UnityEngine;
using UnityModManagerNet;

namespace TrackPlacer
{
	/// <summary>Gespeicherte Einstellungen der Play-Mod (UMM-Settings.xml im Mod-Ordner). Rein lokal – nichts davon
	/// kommt vom Host, der Kamera-Ausgleich betrifft nur die eigene Ansicht.</summary>
	public class PlaySettings : UnityModManager.ModSettings
	{
		public bool CameraLevelFix = false; // optional: Kamera neigt sich im Fahrzeug exakt mit, außerhalb gerade
		public float CameraLevelMax = 15f;
		public bool DebugMode = false;

		public override void Save(UnityModManager.ModEntry modEntry) => Save(this, modEntry);

		/// <summary>Werte an die Laufzeit-Teile weitergeben.</summary>
		public void Apply()
		{
			World.CameraLevelFix.Enabled = CameraLevelFix;
			World.CameraLevelFix.MaxRoll = CameraLevelMax;
		}

		// ------------------------------------------------------------------ GUI

		public void Draw(string status, System.Collections.Generic.IEnumerable<(string id, string name, string author, int tracks, int clones)> scenes)
		{
			CaptureArea();

			Header("gui.scenes", Tip("gui.scenes", "tip.scenes"));
			if (!string.IsNullOrEmpty(status)) GUILayout.Label(status);
			foreach (var s in scenes)
				GUILayout.Label(s.author.Length > 0
					? PlayLoc.T("scene.lineby", s.name, s.author, s.tracks, s.clones)
					: PlayLoc.T("scene.line", s.name, s.tracks, s.clones));

			GUILayout.Space(6);
			CameraLevelFix = Toggle(CameraLevelFix, "gui.camera", Tip("gui.camera", "tip.camera"));
			if (CameraLevelFix)
				CameraLevelMax = Mathf.Round(FloatSlider("gui.cameramax", CameraLevelMax, 5f, 30f, CameraLevelMax.ToString("0", CultureInfo.InvariantCulture) + "°",
					Tip("gui.cameramax", "tip.cameramax", CameraLevelMax.ToString("0", CultureInfo.InvariantCulture))));
			Apply();

			if (DebugMode)
			{
				GUILayout.Space(6);
				GUILayout.Label("<b>" + PlayLoc.T("gui.diag") + "</b>");
				if (GUILayout.Button(PlayLoc.T("gui.diagcars"), GUILayout.Width(380))) JobDiagnostics.LogCarsNearPlayer();
				if (GUILayout.Button(PlayLoc.T("gui.diagcolliders"), GUILayout.Width(380))) JobDiagnostics.LogCollidersAroundPlayer();
			}

			GUILayout.Space(6);
			DebugMode = ToggleRight(DebugMode, "gui.debug", Tip("gui.debug", "tip.debug"));

			// MUSS der letzte Aufruf sein
			DrawTooltip();
		}

		// ------------------------------------------------------------------ Bausteine (wie LongerLoadingDelay/CircleHauls)

		private static string Tip(string titleKey, string tipKey, params object[] args) =>
			"<b>" + PlayLoc.T(titleKey) + "</b>\n" + (args.Length > 0 ? PlayLoc.T(tipKey, args) : PlayLoc.T(tipKey));

		private static GUIStyle? _tipStyle;
		private static GUIStyle? _boxStyle;
		private const float LabelWidth = 340f, SliderWidth = 220f, ValueWidth = 60f;

		private static void Header(string key, string tip)
		{
			GUILayout.BeginHorizontal();
			GUILayout.Label("<b>" + PlayLoc.T(key) + "</b>", GUILayout.ExpandWidth(false));
			TipIcon(tip);
			GUILayout.FlexibleSpace();
			GUILayout.EndHorizontal();
		}

		private static void TipIcon(string tip)
		{
			if (string.IsNullOrEmpty(tip)) return;
			if (_tipStyle == null)
			{
				_tipStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
				_tipStyle.normal.textColor = new Color(1f, 0.8f, 0.3f);
			}
			GUILayout.Label(new GUIContent(" ?", tip), _tipStyle, GUILayout.ExpandWidth(false));
		}

		private static bool Toggle(bool value, string labelKey, string tip)
		{
			GUILayout.BeginHorizontal();
			value = GUILayout.Toggle(value, " " + PlayLoc.T(labelKey), GUILayout.ExpandWidth(false));
			TipIcon(tip);
			GUILayout.FlexibleSpace();
			GUILayout.EndHorizontal();
			return value;
		}

		/// <summary>Schalter ganz rechts unten (Debug).</summary>
		private static bool ToggleRight(bool value, string labelKey, string tip)
		{
			GUILayout.BeginHorizontal();
			GUILayout.FlexibleSpace();
			value = GUILayout.Toggle(value, " " + PlayLoc.T(labelKey), GUILayout.ExpandWidth(false));
			TipIcon(tip);
			GUILayout.Space(8);
			GUILayout.EndHorizontal();
			return value;
		}

		private static void SliderLabel(string labelKey, string tip)
		{
			GUILayout.BeginHorizontal(GUILayout.Width(LabelWidth));
			GUILayout.Label(PlayLoc.T(labelKey), GUILayout.ExpandWidth(false));
			TipIcon(tip);
			GUILayout.FlexibleSpace();
			GUILayout.EndHorizontal();
		}

		private static float FloatSlider(string labelKey, float value, float min, float max, string shown, string tip)
		{
			GUILayout.BeginHorizontal();
			SliderLabel(labelKey, tip);
			value = GUILayout.HorizontalSlider(value, min, max, GUILayout.Width(SliderWidth));
			GUILayout.Label(shown, GUILayout.Width(ValueWidth));
			GUILayout.FlexibleSpace();
			GUILayout.EndHorizontal();
			return value;
		}

		private static void CaptureArea()
		{
			var r = GUILayoutUtility.GetRect(0f, 0f, GUILayout.ExpandWidth(true));
			if (Event.current.type == EventType.Repaint && r.width > 50f) TooltipOverlay.SettingsWidth = r.width;
		}

		/// <summary>Tooltip nicht hier zeichnen (läge unter den übrigen UMM-Zeilen), sondern an TooltipOverlay übergeben.</summary>
		private static void DrawTooltip()
		{
			if (Event.current.type != EventType.Repaint || string.IsNullOrEmpty(GUI.tooltip)) return;
			if (_boxStyle == null)
			{
				_boxStyle = new GUIStyle(GUI.skin.label)
				{
					wordWrap = true,
					richText = true,
					alignment = TextAnchor.UpperLeft,
					padding = new RectOffset(10, 10, 8, 8),
				};
				_boxStyle.normal.textColor = Color.white;
			}
			if (!TooltipOverlay.Queue(GUI.tooltip, _boxStyle))
				TooltipOverlay.Draw(GUI.tooltip, Event.current.mousePosition, _boxStyle);
			GUI.tooltip = "";
		}
	}
}
