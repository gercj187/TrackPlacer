using System.Linq;
using System.Text;
using CommsRadioAPI;
using DV;
using UnityEngine;
using InputAction = CommsRadioAPI.InputAction;

namespace TrackPlacer.Radio
{
	/// <summary>
	/// Debug-Hilfe: schreibt ins Log, was unter dem Laser liegt (Objekt, Hierarchie, Komponenten, Meshes, Materialien)
	/// sowie alle Renderer, deren Bounds den Trefferpunkt enthalten – auch ohne Collider, z. B. Übergangs-Abdeckungen.
	/// </summary>
	internal static class Inspector
	{
		public static string Inspect(Transform signalOrigin)
		{
			var sb = new StringBuilder();
			Ray ray = new Ray(signalOrigin.position, signalOrigin.forward);
			var hits = Physics.RaycastAll(ray, Main.Settings.maxDistance, ~0, QueryTriggerInteraction.Collide)
				.Where(h => !h.transform.IsChildOf(signalOrigin.root))
				.OrderBy(h => h.distance)
				.Take(3)
				.ToArray();
			if (hits.Length == 0) return Tr.T("Kein Treffer", "No hit");

			Vector3 p = hits[0].point;
			sb.AppendLine($"=== Inspektor bei {p - WorldMover.currentMove} (statisch) ===");
			foreach (var h in hits)
			{
				sb.AppendLine($"Collider: {Path(h.transform)}  (Layer {LayerMask.LayerToName(h.collider.gameObject.layer)}, {h.distance:F1} m)");
				AppendObject(sb, h.transform, "  ");
			}

			sb.AppendLine("Renderer, deren Bounds den Punkt enthalten:");
			int n = 0;
			foreach (var r in Object.FindObjectsOfType<MeshRenderer>())
			{
				var b = r.bounds;
				b.Expand(0.3f);
				if (!b.Contains(p)) continue;
				var mf = r.GetComponent<MeshFilter>();
				string mats = string.Join(", ", r.sharedMaterials.Where(m => m != null).Select(m => $"{m.name} [{m.shader?.name}]"));
				sb.AppendLine($"  {Path(r.transform)} | Mesh {mf?.sharedMesh?.name ?? "-"} | {mats}");
				if (++n >= 25) { sb.AppendLine("  …"); break; }
			}

			// Schilder (Geschwindigkeit, Neigung …): Daten-Komponenten im Umfeld des Treffers ausgeben
			var root = hits[0].transform;
			for (int up = 0; up < 3 && root.parent != null; up++) root = root.parent;
			int dumped = 0;
			foreach (var c in root.GetComponentsInChildren<Component>(true))
			{
				if (c == null || c is Transform) continue;
				string tn = c.GetType().Name;
				if (!(tn.Contains("Sign") || tn.StartsWith("TMP") || tn.Contains("TextMesh"))) continue;
				sb.AppendLine($"Daten {Path(c.transform)} :: {c.GetType().FullName}");
				Dump(sb, c, "    ", 0);
				if (++dumped >= 12) break;
			}

			// Lok-Spawner des Spiels (für eigene Spawnpunkte): Aufbau der ersten Spawner ins Log
			var spawnerType = FindType("StationLocoSpawner");
			if (spawnerType != null)
			{
				var all = Object.FindObjectsOfType(spawnerType);
				sb.AppendLine($"StationLocoSpawner in der Szene: {all.Length}");
				foreach (var o in all.Take(2))
				{
					var c = (Component)o;
					sb.AppendLine($"Spawner {Path(c.transform)}");
					Dump(sb, c, "    ", 0);
				}
			}

			Main.Log(sb.ToString());
			return hits[0].transform.name;
		}

		private static System.Type? FindType(string name)
		{
			foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
			{
				System.Type[] types;
				try { types = asm.GetTypes(); } catch { continue; }
				foreach (var t in types) if (t.Name == name) return t;
			}
			return null;
		}

		/// <summary>Alle Felder eines Objekts (auch private) mit Typ und Wert; Listen mit Anzahl und den ersten Einträgen.</summary>
		private static void Dump(StringBuilder sb, object obj, string indent, int depth)
		{
			const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
			var type = obj.GetType();
			int n = 0;
			for (var t = type; t != null && t != typeof(MonoBehaviour) && t != typeof(Component) && t != typeof(object); t = t.BaseType)
			{
				foreach (var f in t.GetFields(all | System.Reflection.BindingFlags.DeclaredOnly))
				{
					if (++n > 40) { sb.AppendLine(indent + "…"); return; }
					object? v;
					try { v = f.GetValue(obj); } catch { v = "?"; }
					sb.AppendLine($"{indent}{f.FieldType.Name} {f.Name} = {Short(v)}");
					if (depth >= 2 || v == null || v is string || v is Object || f.FieldType.IsPrimitive || f.FieldType.IsEnum) continue;
					if (v is System.Collections.IEnumerable list)
					{
						int k = 0;
						foreach (var item in list)
						{
							if (++k > 3) { sb.AppendLine(indent + "  …"); break; }
							sb.AppendLine($"{indent}  [{k - 1}] {Short(item)}");
							if (item != null && !(item is string) && !(item is Object) && !item.GetType().IsPrimitive && !item.GetType().IsEnum) Dump(sb, item, indent + "    ", depth + 1);
						}
					}
					else if (f.FieldType.IsValueType || f.FieldType.IsClass) Dump(sb, v, indent + "  ", depth + 1);
				}
			}
			// TextMeshPro: angezeigter Text
			var text = type.GetProperty("text");
			if (text != null && text.PropertyType == typeof(string))
			{
				try { sb.AppendLine($"{indent}text = \"{text.GetValue(obj)}\""); } catch { }
			}
		}

		private static string Short(object? v)
		{
			if (v == null) return "null";
			if (v is Object uo) return uo == null ? "null (zerstört)" : $"{uo.name} ({uo.GetType().Name})";
			if (v is System.Collections.ICollection c && !(v is string)) return $"{v.GetType().Name} (Anzahl {c.Count})";
			string s = v.ToString() ?? "";
			return s.Length > 120 ? s.Substring(0, 120) + "…" : s;
		}

		private static void AppendObject(StringBuilder sb, Transform t, string indent)
		{
			foreach (var c in t.GetComponents<Component>())
				if (c != null && !(c is Transform)) sb.AppendLine($"{indent}- {c.GetType().FullName}");
			var r = t.GetComponent<Renderer>();
			if (r != null)
				foreach (var m in r.sharedMaterials) if (m != null) sb.AppendLine($"{indent}  Material: {m.name} [{m.shader?.name}]");
		}

		private static string Path(Transform t)
		{
			var parts = new System.Collections.Generic.List<string>();
			for (var x = t; x != null && parts.Count < 8; x = x.parent) parts.Insert(0, x.name);
			return string.Join("/", parts);
		}
	}

	internal sealed class InspectState : AStateBehaviour
	{
		public InspectState(string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Inspektor", "Inspector"),
			contentText: message ?? Tr.T("Zielen + Klick =\nObjekt ins Log schreiben", "Aim + click =\nwrite object to log"),
			actionText: Tr.Act("PRÜFEN"),
			buttonBehaviour: ButtonBehaviourType.Regular))
		{ }

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			string name = Inspector.Inspect(utility.SignalOrigin);
			utility.PlaySound(VanillaSoundCommsRadio.Confirm);
			return new InspectState(ConfirmState.Trim(name) + Tr.T("\nDetails im Player.log", "\nDetails in Player.log"));
		}
	}
}
