using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace TrackPlacer
{
	/// <summary>
	/// Übersetzungen der Play-Mod aus lang\<code>.json (UTF-8 ohne BOM) im Mod-Ordner – 26 Spielsprachen,
	/// Sprache immer aus dem Spiel (I2), Englisch fest eingebaut als Rückfall. Muttersprachler können die Dateien
	/// im Mod-Ordner selbst korrigieren. (Der Editor bleibt bewusst bei Deutsch/Englisch über Tr.T.)
	/// </summary>
	public static class PlayLoc
	{
		private static readonly Dictionary<string, Dictionary<string, string>> Langs =
			new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

		private static readonly Dictionary<string, string> BuiltInEnglish = new Dictionary<string, string>
		{
			["status.editor"] = "Track Placer Editor is active – scenes are not loaded (the editor takes precedence). Disable the editor to play.",
			["status.none"] = "No scenes installed.",
			["status.loaded"] = "{0} scene(s) loaded: {1} tracks, {2} switches, {3} clones, {4} removed original tracks.",
			["gui.scenes"] = "Installed scenes",
			["tip.scenes"] = "Scenes are track layouts exported from the Track Placer editor (data only). Each scene is a separate mod.\n• Scenes are loaded once when the game starts\n• Newly installed scenes only after a restart\n• Scenes from different authors are merged",
			["scene.line"] = "• {0} – {1} tracks, {2} clones",
			["scene.lineby"] = "• {0} by {1} – {2} tracks, {3} clones",
			["gui.camera"] = "Camera tilt on superelevation",
			["tip.camera"] = "Optional. The game only tilts the camera with the locomotive from a certain angle and sometimes leaves it tilted.\n• In a vehicle: the camera tilts exactly with the vehicle – every degree of superelevation at once\n• Outside a vehicle: the camera is kept level\n• Larger tilts (tipping over, derailing) are left to the game\n• Nothing is changed in VR",
			["gui.cameramax"] = "Adjust up to",
			["tip.cameramax"] = "Up to this sideways tilt the camera is adjusted.\n• Currently: {0}°\n• Track Placer superelevation reaches about 8° at most",
			["gui.debug"] = "Debug",
			["tip.debug"] = "Shows diagnostic tools that write details to the UMM log.\n• Only needed for troubleshooting",
			["gui.diag"] = "Diagnostics",
			["gui.diagcars"] = "Cars and their tracks to log (300 m radius)",
			["gui.diagcolliders"] = "Solid colliders around me to log (12 m)",
			["mp.mismatch"] = "TrackPlacer: your scenes do not match the host's – tracks can differ and trains may derail.\nHost: {0}\nYou: {1}",
			["mp.mismatch.host"] = "TrackPlacer: player {0} has different scenes: {1}",
		};

		public static void LoadFrom(string? modPath)
		{
			Langs.Clear();
			Langs["en"] = new Dictionary<string, string>(BuiltInEnglish);
			string dir = Path.Combine(modPath ?? string.Empty, "lang");
			if (!Directory.Exists(dir)) return;
			foreach (var file in Directory.GetFiles(dir, "*.json"))
			{
				try
				{
					string text = File.ReadAllText(file, Encoding.UTF8).TrimStart('\uFEFF');
					var dict = JsonConvert.DeserializeObject<Dictionary<string, string>>(text);
					if (dict == null) continue;
					string code = Path.GetFileNameWithoutExtension(file);
					if (!Langs.TryGetValue(code, out var target)) Langs[code] = target = new Dictionary<string, string>();
					foreach (var kv in dict) target[kv.Key] = kv.Value;
				}
				catch (Exception ex) { Main.Log($"Sprachdatei {Path.GetFileName(file)} fehlerhaft: {ex.Message}"); }
			}
		}

		private static System.Reflection.PropertyInfo? s_i2Code;
		private static bool s_i2Searched;

		/// <summary>Spielsprache aus I2.Loc.LocalizationManager.CurrentLanguageCode (per Reflection).</summary>
		public static string CurrentCode
		{
			get
			{
				string? code = null;
				try
				{
					if (!s_i2Searched)
					{
						s_i2Searched = true;
						var type = Type.GetType("I2.Loc.LocalizationManager, I2.Localization");
						s_i2Code = type?.GetProperty("CurrentLanguageCode", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
					}
					code = s_i2Code?.GetValue(null) as string;
				}
				catch { }
				return string.IsNullOrEmpty(code) ? "en" : Resolve(code!);
			}
		}

		/// <summary>Spielcode → Sprachdatei (zh-Hans/zh-HK, pt, nb … werden zugeordnet).</summary>
		private static string Resolve(string code)
		{
			code = code.Replace('_', '-');
			if (Langs.ContainsKey(code)) return code;
			string lower = code.ToLowerInvariant();
			string lang = lower.Split('-')[0];
			switch (lang)
			{
				case "zh": return lower.Contains("tw") || lower.Contains("hk") || lower.Contains("mo") || lower.Contains("hant") ? "zh-TW" : "zh-CN";
				case "pt": return lower.Contains("br") ? "pt-BR" : "pt-PT";
				case "nb":
				case "nn": return "no";
			}
			return lang;
		}

		public static string T(string key)
		{
			if (Langs.TryGetValue(CurrentCode, out var d) && d.TryGetValue(key, out var s) && !string.IsNullOrEmpty(s)) return s;
			if (Langs.TryGetValue("en", out var en) && en.TryGetValue(key, out var e)) return e;
			return BuiltInEnglish.TryGetValue(key, out var b) ? b : key;
		}

		public static string T(string key, params object[] args)
		{
			try { return string.Format(T(key), args); }
			catch { return T(key); }
		}
	}
}
