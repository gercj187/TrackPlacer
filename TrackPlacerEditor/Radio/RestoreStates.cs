using CommsRadioAPI;
using DV;
using TrackPlacer.Data;
using TrackPlacer.World;
using UnityEngine;
using InputAction = CommsRadioAPI.InputAction;

namespace TrackPlacer.Radio
{
	// ======================================================================
	// Entfernen → „Originale zurückholen“: entfernte Spielgleise/-weichen anzielen und wieder zulassen.
	// Entfernte Originale sind unsichtbar – der Laser markiert das nächste als Linie (bis 60 m vom Treffer).
	// Wirksam nach dem Neuladen des Spielstands (das Entfernen greift beim Laden tief in Gleisnetz und Bahnhöfe ein).
	// ======================================================================

	internal sealed class VanillaRestoreState : AStateBehaviour
	{
		private const float PickRadius = 8f;
		private const float HintRadius = 60f;
		private readonly RemovedVanilla? target;
		private readonly bool inReach;

		public VanillaRestoreState(RemovedVanilla? target, bool inReach = false, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Originale zurückholen", "Restore originals"),
			contentText: message ?? Describe(target, inReach),
			actionText: Tr.Act(target != null && inReach ? "ZURÜCKHOLEN" : "ZIELEN"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.target = target;
			this.inReach = inReach;
		}

		private static string Describe(RemovedVanilla? t, bool inReach)
		{
			int n = LayoutStore.Layout.removedVanilla.Count;
			if (n == 0) return Tr.T("Keine entfernten Originale\nRad = Menü", "No removed originals\nWheel = menu");
			if (t == null) return Tr.T($"{n} entfernt\nLaser in die Nähe eines\nentfernten Gleises\nRad = Menü", $"{n} removed\nAim near a\nremoved track\nWheel = menu");
			string name = t.name.Length > 24 ? t.name.Substring(0, 24) : t.name;
			return inReach
				? Tr.T($"{name}\nKlick = zurückholen\n(nach Neuladen sichtbar)", $"{name}\nClick = restore\n(visible after reload)")
				: Tr.T($"{name}\nNäher ran (markierte Linie)", $"{name}\nGet closer (marked line)");
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous)
		{
			if (previous is not VanillaRestoreState) PlacerSession.ShowHighlight(null);
		}

		public override AStateBehaviour OnUpdate(CommsRadioUtility utility)
		{
			PlacerSession.UpdateHit(utility.SignalOrigin, allowSnap: false);
			RemovedVanilla? best = null;
			float bestD = HintRadius * HintRadius;
			if (PlacerSession.Hit.HasValue)
			{
				Vector3 p = PlacerSession.Hit.Value;
				foreach (var r in LayoutStore.Layout.removedVanilla)
				{
					// grobe Vorauswahl über die Mitte (Gleise sind selten länger als 2 × 400 m)
					if (new Vector2(r.Mid.x - p.x, r.Mid.z - p.z).sqrMagnitude > 450f * 450f) continue;
					foreach (var q in VanillaRemover.RemovedLine(r))
					{
						if (Mathf.Abs(q.y - p.y) > 8f) continue;
						float d = new Vector2(q.x - p.x, q.z - p.z).sqrMagnitude;
						if (d < bestD) { bestD = d; best = r; }
					}
				}
			}
			bool reach = best != null && bestD <= PickRadius * PickRadius;
			if (best?.id == target?.id && reach == inReach) return this;
			if (best != null) PlacerSession.HighlightOutline(VanillaRemover.RemovedLine(best));
			else PlacerSession.ShowHighlight(null);
			return new VanillaRestoreState(best, reach);
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action != InputAction.Activate) return PlacerMenu.Return();
			if (target == null || !inReach)
			{
				utility.PlaySound(VanillaSoundCommsRadio.Cancel);
				return new VanillaRestoreState(target, inReach); // Klick muss den Zustand wechseln (CommsRadioAPI)
			}
			if (!LayoutStore.RestoreRemovedVanilla(target.id))
			{
				utility.PlaySound(VanillaSoundCommsRadio.Warning);
				return new VanillaRestoreState(null);
			}
			Main.Log($"Original zurückgeholt (wirksam nach Neuladen): {target.name}");
			utility.PlaySound(VanillaSoundCommsRadio.Confirm);
			PlacerSession.ShowHighlight(null);
			return new VanillaRestoreState(null, false, Tr.T("Zurückgeholt – erscheint\nnach dem Neuladen des\nSpielstands wieder\nZielen = weiteres", "Restored – appears again\nafter reloading\nthe save\nAim = next"));
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not VanillaRestoreState) PlacerSession.ShowHighlight(null);
		}
	}
}
