using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using TrackPlacer.Data;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TrackPlacer.World
{
	/// <summary>
	/// Streckenschilder des Spiels (Geschwindigkeit, Vorankündigung, Steigung) selbst setzen.
	///
	/// Die Schilder entstehen im Spiel beim Bauen der Welt (DV.SignPlacer) und liegen gestreamt in den Kacheln
	/// (Near_SignGenerator(Clone): SignGeneratorData + SignAnchor mit [Sign0…n] + TextMeshPro). Als Vorlage dient ein
	/// geladenes Schild mit der gewünschten Art: es wird einmal kopiert, auf diese eine Tafel reduziert und als
	/// unsichtbare Vorlage behalten – danach braucht der Bau keine geladene Kachel mehr. Text = Wert (km/h ÷ 10 bzw. %).
	/// Alles über Reflection (DV.SignPlacer wird nicht referenziert).
	/// </summary>
	internal static class SpeedSignBuilder
	{
		private const string NamePrefix = "[TP]_speed_";
		private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

		/// <summary>Angebotene Arten (Namen aus DV.Signs.SignType).</summary>
		public static readonly string[] Kinds =
		{
			"SpeedLimit", "SpeedLimitOld", "SpeedLimitYellowOld",
			"UpcomingSpeedDown", "UpcomingSpeedDownOld", "UpcomingSpeedUp", "UpcomingSpeedUpOld",
			"GradeUp", "GradeUpOld", "GradeDown", "GradeDownOld", "GradeFlat", "GradeFlatOld",
		};

		public static string KindLabel(string k) => k switch
		{
			"SpeedLimit" => Tr.T("Höchstgeschwindigkeit", "Speed limit"),
			"SpeedLimitOld" => Tr.T("Höchstgeschw. (alt)", "Speed limit (old)"),
			"SpeedLimitYellowOld" => Tr.T("Höchstgeschw. gelb (alt)", "Speed limit yellow (old)"),
			"UpcomingSpeedDown" => Tr.T("Ankündigung langsamer", "Upcoming slow down"),
			"UpcomingSpeedDownOld" => Tr.T("Ankünd. langsamer (alt)", "Upcoming slow down (old)"),
			"UpcomingSpeedUp" => Tr.T("Ankündigung schneller", "Upcoming speed up"),
			"UpcomingSpeedUpOld" => Tr.T("Ankünd. schneller (alt)", "Upcoming speed up (old)"),
			"GradeUp" => Tr.T("Steigung", "Grade up"),
			"GradeUpOld" => Tr.T("Steigung (alt)", "Grade up (old)"),
			"GradeDown" => Tr.T("Gefälle", "Grade down"),
			"GradeDownOld" => Tr.T("Gefälle (alt)", "Grade down (old)"),
			"GradeFlat" => Tr.T("Ebene", "Flat"),
			"GradeFlatOld" => Tr.T("Ebene (alt)", "Flat (old)"),
			_ => k,
		};

		public static bool IsGrade(string k) => k.StartsWith("Grade");
		public static bool HasValue(string k) => !k.StartsWith("GradeFlat");

		/// <summary>Anzeige des Werts: km/h bzw. %.</summary>
		public static string ValueLabel(string k, float v) =>
			!HasValue(k) ? "–" : IsGrade(k) ? v.ToString("0.0", CultureInfo.InvariantCulture) + " %" : Mathf.RoundToInt(v) + " km/h";

		internal sealed class SpeedSignMarker : MonoBehaviour { public string id = ""; }

		private sealed class Proto
		{
			public GameObject go = null!;
			public string origText = "";
		}

		private static readonly Dictionary<string, GameObject> s_built = new Dictionary<string, GameObject>();
		private static readonly Dictionary<string, Proto> s_proto = new Dictionary<string, Proto>();
		private static readonly Dictionary<string, int> s_scanGen = new Dictionary<string, int>();
		private static GameObject? s_preview;
		private static string s_previewKind = "";
		private static GameObject? s_protoRoot;

		public static IReadOnlyDictionary<string, GameObject> Built => s_built;

		private static Type? s_tData, s_tHover, s_tDebug, s_tTmp;
		private static Type? FindType(string full)
		{
			foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
			{
				Type? t = null;
				try { t = a.GetType(full, false); } catch { }
				if (t != null) return t;
			}
			return null;
		}
		private static Type? TData => s_tData ??= FindType("DV.Signs.SignGeneratorData");
		private static Type? THover => s_tHover ??= FindType("DV.Signs.SignHover");
		private static Type? TDebug => s_tDebug ??= FindType("DV.Signs.SignDebug");
		private static Type? TTmp => s_tTmp ??= FindType("TMPro.TMP_Text");

		public static void OnWorldUnloaded()
		{
			s_built.Clear();
			s_scanGen.Clear();
			HidePreview();
			// Vorlagen bleiben (unsichtbar, DontDestroyOnLoad) – sie hängen an keiner Kachel
		}

		// ---------- Text ----------

		/// <summary>Schildtext aus dem Wert, im Stil der Vorlage (z. B. „6“ für 60 km/h, „+0.5“ für 0,5 %).</summary>
		public static string TextFor(string kind, float value, string origText)
		{
			if (!HasValue(kind)) return origText;
			if (IsGrade(kind))
			{
				string s = Mathf.Abs(value).ToString("0.0", CultureInfo.InvariantCulture);
				if (origText.StartsWith("+")) return "+" + s;
				if (origText.StartsWith("-") || origText.StartsWith("−")) return "-" + s;
				return s;
			}
			int tens = Mathf.Clamp(Mathf.RoundToInt(value / 10f), 1, 99);
			return tens.ToString(CultureInfo.InvariantCulture);
		}

		// ---------- Vorlage ----------

		/// <summary>Vorlage für die Art; sucht nur, wenn seit dem letzten erfolglosen Versuch eine Kachel geladen wurde.</summary>
		public static bool TryProto(string kind, out GameObject? go, out string error)
		{
			go = null; error = "";
			if (s_proto.TryGetValue(kind, out var p) && p.go != null) { go = p.go; return true; }
			if (TData == null) { error = "DV.Signs.SignGeneratorData fehlt"; return false; }
			int gen = SourceRetry.Generation;
			if (s_scanGen.TryGetValue(kind, out int g) && g == gen)
			{
				error = Tr.T("Kein solches Schild in der Nähe geladen (Vorlage)", "No such sign loaded nearby (template)");
				return false;
			}
			s_scanGen[kind] = gen;

			// passendes Spielschild suchen: möglichst wenige Tafeln, gesuchte Tafel möglichst unten
			Component? best = null; int bestIdx = -1, bestScore = int.MaxValue; string bestText = "";
			var fParams = TData.GetField("signParameters", Inst);
			foreach (var obj in Object.FindObjectsOfType(TData))
			{
				if (obj is not Component c || c == null || c.name.StartsWith(NamePrefix)) continue;
				if (fParams?.GetValue(c) is not Array arr) continue;
				for (int i = 0; i < arr.Length; i++)
				{
					var prm = arr.GetValue(i);
					if (prm == null) continue;
					if (prm.GetType().GetField("type", Inst)?.GetValue(prm)?.ToString() != kind) continue;
					int score = arr.Length * 10 + i;
					if (score < bestScore)
					{
						bestScore = score; best = c; bestIdx = i;
						bestText = prm.GetType().GetField("signText", Inst)?.GetValue(prm) as string ?? "";
					}
				}
			}
			if (best == null)
			{
				error = Tr.T("Kein solches Schild in der Nähe geladen (Vorlage)", "No such sign loaded nearby (template)");
				return false;
			}
			var proto = MakeProto(best.gameObject, bestIdx);
			s_proto[kind] = new Proto { go = proto, origText = bestText };
			Main.Log($"Schild-Vorlage {kind}: {CloneHelper.PathOf(best.transform)} (Tafel {bestIdx}, Text „{bestText}“)");
			go = proto;
			return true;
		}

		/// <summary>Kopie des Spielschilds, reduziert auf eine Tafel; unsichtbar und szenenunabhängig aufbewahrt.</summary>
		private static GameObject MakeProto(GameObject src, int idx)
		{
			if (s_protoRoot == null)
			{
				s_protoRoot = new GameObject("[TrackPlacer] Schild-Vorlagen");
				s_protoRoot.SetActive(false);
				Object.DontDestroyOnLoad(s_protoRoot);
			}
			var copy = Object.Instantiate(src, s_protoRoot.transform);
			copy.name = "proto_" + src.name;
			copy.transform.localPosition = Vector3.zero;
			copy.transform.localRotation = Quaternion.identity; // Drehung des Spielschilds herausrechnen (Lage kommt beim Setzen)

			// Tafeln [Sign0…n]: nur die gesuchte behalten, an den Platz der untersten
			var panels = copy.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith("[Sign")).ToList();
			Transform? keep = panels.FirstOrDefault(t => t.name == "[Sign" + idx + "]");
			Vector3? lowest = panels.Count > 0 ? panels.OrderBy(t => t.localPosition.y).First().localPosition : (Vector3?)null;
			foreach (var t in panels) if (t != keep) Object.DestroyImmediate(t.gameObject);
			if (keep != null && lowest.HasValue) keep.localPosition = new Vector3(keep.localPosition.x, lowest.Value.y, keep.localPosition.z);

			// Daten auf diese eine Tafel kürzen
			try
			{
				var data = TData != null ? copy.GetComponent(TData) : null;
				var fParams = TData?.GetField("signParameters", Inst);
				if (data != null && fParams?.GetValue(data) is Array arr && idx < arr.Length)
				{
					var one = Array.CreateInstance(arr.GetType().GetElementType()!, 1);
					one.SetValue(arr.GetValue(idx), 0);
					fParams.SetValue(data, one);
				}
				var hover = THover != null ? copy.GetComponentInChildren(THover, true) : null;
				if (hover != null)
				{
					var fTypes = THover!.GetField("signTypes", Inst);
					if (fTypes?.GetValue(hover) is IList list && idx < list.Count)
					{
						var item = list[idx];
						list.Clear();
						list.Add(item);
					}
					var fRends = THover.GetField("renderers", Inst);
					if (fRends != null && fRends.FieldType == typeof(MeshRenderer[]))
						fRends.SetValue(hover, ((Component)hover).GetComponentsInChildren<MeshRenderer>(true));
				}
			}
			catch (Exception e) { Main.Log("Schild-Vorlage: Daten nicht gekürzt: " + e.Message); }

			// LOD: nur noch die Detailstufe 0 mit vorhandenen Renderern (gröbere Stufen zeigten sonst die ganze Tafelreihe)
			foreach (var lg in copy.GetComponentsInChildren<LODGroup>(true))
			{
				var lods = lg.GetLODs();
				if (lods.Length == 0) continue;
				var keepR = new HashSet<Renderer>(lods[0].renderers.Where(r => r != null));
				for (int i = 1; i < lods.Length; i++)
					foreach (var r in lods[i].renderers) if (r != null && !keepR.Contains(r)) r.enabled = false;
				lg.SetLODs(new[] { new LOD(lods[lods.Length - 1].screenRelativeTransitionHeight, keepR.ToArray()) });
			}
			return copy;
		}

		private static void SetTexts(GameObject root, string origText, string text)
		{
			try
			{
				if (TTmp != null)
				{
					var pText = TTmp.GetProperty("text");
					foreach (var tmp in root.GetComponentsInChildren(TTmp, true))
					{
						var cur = pText?.GetValue(tmp) as string;
						if (cur == origText || string.IsNullOrEmpty(origText)) pText?.SetValue(tmp, text);
					}
				}
				var hover = THover != null ? root.GetComponentInChildren(THover, true) : null;
				if (hover != null && THover!.GetField("signTypes", Inst)?.GetValue(hover) is IList list)
					foreach (var item in list) item?.GetType().GetField("text", Inst)?.SetValue(item, text);
				var dbg = TDebug != null ? root.GetComponent(TDebug) : null;
				TDebug?.GetField("text", Inst)?.SetValue(dbg, text);
				var data = TData != null ? root.GetComponent(TData) : null;
				if (data != null && TData!.GetField("signParameters", Inst)?.GetValue(data) is Array arr && arr.Length > 0)
				{
					var prm = arr.GetValue(0);
					prm?.GetType().GetField("signText", Inst)?.SetValue(prm, text);
					arr.SetValue(prm, 0); // falls Struct
				}
			}
			catch (Exception e) { Main.Log("Schildtext nicht gesetzt: " + e.Message); }
		}

		// ---------- Bauen ----------

		public static bool Build(PlacedSpeedSign s, out string error)
		{
			error = "";
			if (s_built.TryGetValue(s.id, out var have) && have != null) return true;
			if (!GameAccess.TracksReady || GameAccess.Registry == null) { error = "Welt nicht bereit"; return false; }
			if (!TryProto(s.kind, out var proto, out error) || proto == null) return false;
			var p = s_proto[s.kind];
			var go = Object.Instantiate(proto);
			go.name = NamePrefix + s.id;
			go.AddComponent<SpeedSignMarker>().id = s.id;
			SetTexts(go, p.origText, TextFor(s.kind, s.value, p.origText));
			go.transform.SetPositionAndRotation(s.Position + GameAccess.OriginShift, Quaternion.Euler(0f, s.yaw, 0f));
			go.transform.SetParent(GameAccess.Registry.TrackRootParent, true);
			go.SetActive(true);
			s_built[s.id] = go;
			return true;
		}

		public static bool Remove(string id)
		{
			if (s_built.TryGetValue(id, out var go) && go != null) Object.Destroy(go);
			return s_built.Remove(id);
		}

		/// <summary>Neu aufbauen (nach Änderung von Art/Wert/Drehung).</summary>
		public static bool Rebuild(PlacedSpeedSign s, out string error)
		{
			Remove(s.id);
			return Build(s, out error);
		}

		/// <summary>Fehlende Schilder bauen (Läufer alle 2 s; Vorlagensuche nur nach neu geladener Kachel).</summary>
		public static void Tick()
		{
			if (!GameAccess.TracksReady) return;
			foreach (var s in LayoutStore.Layout.speedSigns)
				if (!s_built.TryGetValue(s.id, out var go) || go == null) Build(s, out _);
		}

		public static PlacedSpeedSign? SignAt(Transform? hit)
		{
			var m = hit != null ? hit.GetComponentInParent<SpeedSignMarker>() : null;
			return m != null ? LayoutStore.Layout.speedSigns.Find(x => x.id == m.id) : null;
		}

		// ---------- Vorschau ----------

		public static bool ShowPreview(string kind, Vector3 groundStatic, float yaw)
		{
			if (s_preview == null || s_previewKind != kind)
			{
				HidePreview();
				if (s_preview != null) Object.Destroy(s_preview);
				s_preview = null;
				if (!TryProto(kind, out var proto, out _) || proto == null) return false;
				s_preview = CloneHelper.MakeGhost(proto, "[TrackPlacer] Schild-Vorschau (Geschwindigkeit)");
				s_previewKind = kind;
			}
			s_preview.transform.SetPositionAndRotation(groundStatic + GameAccess.OriginShift, Quaternion.Euler(0f, yaw, 0f));
			if (!s_preview.activeSelf) s_preview.SetActive(true);
			return true;
		}

		public static void HidePreview()
		{
			if (s_preview != null) s_preview.SetActive(false);
		}
	}
}
