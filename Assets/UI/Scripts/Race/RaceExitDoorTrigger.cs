using UnityEngine;

/// <summary>Forwards trigger hits from the exit door's portal collider to the door (future teleport hook).</summary>
public class RaceExitDoorTrigger : MonoBehaviour
{
    public RaceExitDoor door;

    private void OnTriggerEnter(Collider other)
    {
        if (door != null)
            door.HandleTriggerEnter(other);
    }
}
