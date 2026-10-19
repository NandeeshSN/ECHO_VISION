using UnityEngine;

public class ECHO_VISION_Perception : MonoBehaviour
{
    [Header("Sensor Reference")]
    [SerializeField] private ECHO_VISION_RangeSensor rangeSensor;

    [Header("Current Perception")]
    [SerializeField] private string detectedObject = "None";
    [SerializeField] private float obstacleDistance = -1f;
    [SerializeField] private bool groundDetected;
    [SerializeField] private float groundDistance = -1f;

    private void Update()
    {
        if (rangeSensor == null)
            return;

        ReadSensorData();
    }

    private void ReadSensorData()
    {
        detectedObject =
            string.IsNullOrEmpty(rangeSensor.CurrentObject)
                ? "None"
                : rangeSensor.CurrentObject;

        obstacleDistance =
            rangeSensor.CurrentDistance;

        groundDetected =
            rangeSensor.GroundDetected;

        groundDistance =
            rangeSensor.GroundDistance;
    }
}