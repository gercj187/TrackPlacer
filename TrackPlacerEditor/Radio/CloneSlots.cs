using System.Collections.Generic;
using System.IO;
using CommsRadioAPI;
using DV;
using Newtonsoft.Json;
using TrackPlacer.Data;
using TrackPlacer.World;
using UnityEngine;
using InputAction = CommsRadioAPI.InputAction;

namespace TrackPlacer.Radio
{
	/// <summary>Ein belegter Ablage-Slot: wo das Original steht (wie bei PlacedClone) plus Anzeigename.</summary>
	public class CloneSlot
	{
		public string srcParentPath = "";
		public string srcName = "";
		public float[] srcPosition = new float[3];
		public string label = "";
		[JsonIgnore] public Vector3 SrcPosition => PlacedTrack.ToVec(srcPosition);
	}

	/// <summary>
	/// Klon-Ablage mit 10 Slots für häufig benutzte Objekte. Gespeichert wird nur, WO das Original steht
	/// (Datei clone_slots.json im Mod-Ordner, unabhängig vom Layout). Für die laufende Sitzung hält jeder Slot
	/// zusätzlich eine inaktive Vorlage, damit man auch weit vom Original entfernt setzen kann. Nach einem
	/// Neustart entsteht die Vorlage wieder, sobald das Original einmal geladen war.
	/// </summary>
	internal static class CloneSlots
	{
		public const int Count = 10;
		private static CloneSlot?[] s_slots = new CloneSlot?[Count];
		private static readonly GameObject?[] s_templates = new GameObject?[Count];
		private static Transform? s_holder;
		private static bool s_loaded;

		/// <summary>Zuletzt gewählte Position im Klon-Menü: 0 = Sofort, 1–10 = Slot.</summary>
		public static int LastSelection;

		private static string FilePath => Path.Combine(Main.Mod.Path, "clone_slots.json");

		private static void EnsureLoaded()
		{
			if (s_loaded) return;
			s_loaded = true;
			CloneBuilder.TemplateLookup = FindTemplate;
			try
			{
				if (File.Exists(FilePath))
				{
					var list = JsonConvert.DeserializeObject<List<CloneSlot?>>(File.ReadAllText(FilePath));
					if (list != null)
						for (int i = 0; i < Count && i < list.Count; i++) s_slots[i] = list[i];
				}
			}
			catch (System.Exception e) { Main.Log("Klon-Ablage konnte nicht gelesen werden: " + e.Message); }
		}

		private static void Save()
		{
			try { File.WriteAllText(FilePath, JsonConvert.SerializeObject(s_slots, Formatting.Indented)); }
			catch (System.Exception e) { Main.Log("Klon-Ablage konnte nicht gespeichert werden: " + e.Message); }
		}

		/// <summary>Slot (1–10) oder null, wenn leer.</summary>
		public static CloneSlot? Get(int slot)
		{
			EnsureLoaded();
			return slot >= 1 && slot <= Count ? s_slots[slot - 1] : null;
		}

		public static string Label(int slot)
		{
			var s = Get(slot);
			if (s == null) return Tr.T("leer", "empty");
			string n = string.IsNullOrEmpty(s.label) ? s.srcName : s.label;
			return n.Length > 22 ? n.Substring(0, 22) : n;
		}

		private static Transform Holder
		{
			get
			{
				if (s_holder != null) return s_holder;
				var go = new GameObject("[TrackPlacer] Klon-Vorlagen");
				go.SetActive(false);
				Object.DontDestroyOnLoad(go);
				s_holder = go.transform;
				return s_holder;
			}
		}

		private static void DropTemplate(int i)
		{
			if (s_templates[i] != null) Object.Destroy(s_templates[i]);
			s_templates[i] = null;
		}

		/// <summary>Objekt im Slot ablegen (überschreibt).</summary>
		public static void Store(int slot, GameObject source, string parentPath, string name, Vector3 srcStatic)
		{
			EnsureLoaded();
			int i = slot - 1;
			s_slots[i] = new CloneSlot
			{
				srcParentPath = parentPath,
				srcName = name,
				srcPosition = PlacedTrack.FromVec(srcStatic),
				label = name,
			};
			DropTemplate(i);
			try { s_templates[i] = CloneBuilder.MakeTemplate(source, Holder); }
			catch (System.Exception e) { Main.Log($"Klon-Vorlage {name} fehlgeschlagen: {e.Message}"); }
			Save();
		}

		public static void Clear(int slot)
		{
			EnsureLoaded();
			s_slots[slot - 1] = null;
			DropTemplate(slot - 1);
			Save();
		}

		/// <summary>
		/// Quelle zum Setzen: das geladene Original (dabei wird die Vorlage nachgeholt, falls sie fehlt),
		/// sonst die Vorlage dieser Sitzung, sonst null.
		/// </summary>
		public static GameObject? Source(int slot)
		{
			var s = Get(slot);
			if (s == null) return null;
			int i = slot - 1;
			var real = CloneHelper.Find(s.srcParentPath, s.srcName, s.SrcPosition);
			if (real != null)
			{
				if (s_templates[i] == null)
				{
					try { s_templates[i] = CloneBuilder.MakeTemplate(real, Holder); }
					catch (System.Exception e) { Main.Log($"Klon-Vorlage {s.srcName} fehlgeschlagen: {e.Message}"); }
				}
				return real;
			}
			return s_templates[i];
		}

		/// <summary>Für CloneBuilder.Source: passende Vorlage zu einem Klon, dessen Original nicht geladen ist.</summary>
		private static GameObject? FindTemplate(PlacedClone c)
		{
			for (int i = 0; i < Count; i++)
			{
				var s = s_slots[i];
				if (s == null || s_templates[i] == null) continue;
				if (s.srcName != c.srcName || s.srcParentPath != c.srcParentPath) continue;
				if ((s.SrcPosition - c.SrcPosition).sqrMagnitude > 1f) continue;
				return s_templates[i];
			}
			return null;
		}

		/// <summary>Beim Start der Welt: Verweis für CloneBuilder setzen, damit auch gespeicherte Klone die Vorlagen finden.</summary>
		public static void Init() => EnsureLoaded();
	}

	// ======================================================================
	// Klon-Menü: Mausrad wählt „Sofort“ (wie bisher: anzielen + 1:1-Kopie) oder Slot 1–10 der Ablage.
	// ======================================================================

	internal sealed class CloneIdleState : AStateBehaviour
	{
		/// <summary>Positionen im Rad: 0 = Sofort, 1–10 = Slot, 11 = zurück ins Menü.</summary>
		private const int MenuPos = CloneSlots.Count + 1;
		private readonly int sel;

		public CloneIdleState(string? message = null) : this(CloneSlots.LastSelection, message) { }

		public CloneIdleState(int sel, string? message) : base(new CommsRadioState(
			titleText: Tr.T("Objekt klonen", "Clone object"),
			contentText: (message != null ? message + "\n" : "") + Content(sel),
			actionText: Tr.Act(sel == MenuPos ? "MENÜ" : sel == 0 ? "START" : CloneSlots.Get(sel) == null ? "ABLEGEN" : "ÖFFNEN"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.sel = sel;
		}

		private static string Content(int sel)
		{
			if (sel == MenuPos) return Tr.T("Zurück ins Menü", "Back to the menu");
			if (sel == 0) return Tr.T("#  Sofort\nObjekt anzielen und 1:1 kopieren", "#  Instant\nAim at an object and copy it 1:1");
			return $"#  {sel}/{CloneSlots.Count}\n{CloneSlots.Label(sel)}";
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous)
		{
			PlacerSession.ShowHighlight(null);
			PlacerSession.HideCursor();
			CloneBuilder.HidePreview();
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Up || action == InputAction.Down)
			{
				int n = MenuPos + 1;
				int next = (sel + (action == InputAction.Down ? 1 : n - 1)) % n;
				if (next != MenuPos) CloneSlots.LastSelection = next;
				return new CloneIdleState(next, null);
			}
			if (sel == MenuPos) return PlacerMenu.Return();
			utility.PlaySound(VanillaSoundCommsRadio.ModeEnter);
			if (sel == 0) return new ClonePickState(null, null, 0, null);
			if (CloneSlots.Get(sel) == null) return new ClonePickState(null, null, 0, null, sel);
			return new CloneSlotMenuState(sel, 0);
		}
	}

	/// <summary>Belegter Slot: Setzen, neu belegen, leeren, zurück.</summary>
	internal sealed class CloneSlotMenuState : AStateBehaviour
	{
		private static readonly string[] Options = { "SETZEN", "NEU BELEGEN", "LEEREN", "ZURÜCK" };
		private readonly int slot;
		private readonly int sel;

		public CloneSlotMenuState(int slot, int sel, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Ablage ", "Slot ") + $"{slot}/{CloneSlots.Count}",
			contentText: (message != null ? message + "\n" : "") + CloneSlots.Label(slot) + Tr.T("\nMausrad = Auswahl", "\nWheel = select"),
			actionText: Tr.Act(Options[sel]),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.slot = slot; this.sel = sel;
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Up) return new CloneSlotMenuState(slot, (sel + Options.Length - 1) % Options.Length);
			if (action == InputAction.Down) return new CloneSlotMenuState(slot, (sel + 1) % Options.Length);
			switch (sel)
			{
				case 0:
					var src = CloneSlots.Source(slot);
					if (src == null)
					{
						utility.PlaySound(VanillaSoundCommsRadio.Warning);
						return new CloneSlotMenuState(slot, 0, Tr.T("Original noch nicht geladen –\neinmal in die Nähe fahren", "Original not loaded yet –\ngo near it once"));
					}
					utility.PlaySound(VanillaSoundCommsRadio.Confirm);
					return new ClonePlaceState(src, 0f, null, float.NaN, CloneSlots.Get(slot));
				case 1:
					utility.PlaySound(VanillaSoundCommsRadio.Confirm);
					return new ClonePickState(null, null, 0, null, slot);
				case 2:
					CloneSlots.Clear(slot);
					utility.PlaySound(VanillaSoundCommsRadio.Confirm);
					return new CloneIdleState(slot, Tr.T("Slot geleert", "Slot cleared"));
				default:
					return new CloneIdleState(slot, null);
			}
		}
	}
}
