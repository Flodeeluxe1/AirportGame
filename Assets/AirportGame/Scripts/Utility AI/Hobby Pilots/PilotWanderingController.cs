using UnityEngine;

/// <summary>
/// Compatibility component for existing hobby-pilot prefabs.
/// All wandering behaviour is implemented by PedestrianWanderingController.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(PilotInteractionController))]
public class PilotWanderingController : PedestrianWanderingController
{
}