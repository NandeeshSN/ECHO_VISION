using UnityEngine;

public class ECHO_VISION_Perception : MonoBehaviour
{
    [Header("Sensor Reference")]
    [SerializeField] private ECHO_VISION_RangeSensor rangeSensor;

    [Header("Current Perception")]
    [SerializeField] private string detectedObject = "None";
    [SerializeField] private float obstacleDistance = -1f;
    [SerializeField] private float obstacleAngle = -1f;
    [SerializeField] private bool freeSpaceClear = true;
    [SerializeField] private bool groundDetected;
    [SerializeField] private float groundDistance = -1f;
    [SerializeField] private bool groundTraversable;

    public string DetectedObject => detectedObject;
    public float ObstacleDistance => obstacleDistance;
    public float ObstacleAngle => obstacleAngle;
    public bool FreeSpaceClear => freeSpaceClear;
    public bool GroundDetected => groundDetected;
    public float GroundDistance => groundDistance;
    public bool GroundTraversable => groundTraversable;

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

        obstacleAngle =
            rangeSensor.CurrentAngle;

        freeSpaceClear =
            rangeSensor.FreeSpaceClear;

        groundDetected =
            rangeSensor.GroundDetected;

        groundDistance =
            rangeSensor.GroundDistance;

        groundTraversable =
            rangeSensor.GroundTraversable;
    }
}