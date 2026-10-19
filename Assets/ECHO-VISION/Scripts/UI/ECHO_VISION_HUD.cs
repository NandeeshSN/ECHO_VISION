using UnityEngine;
using UnityEngine.UI;

public class ECHO_VISION_HUD : MonoBehaviour
{
    [SerializeField] private ECHO_VISION_Perception perception;
    [SerializeField] private Text telemetryText;

    private string lastTelemetry;

    private void LateUpdate()
    {
        if (perception == null || telemetryText == null)
            return;

        string telemetry = BuildTelemetry();
        if (telemetry == lastTelemetry)
            return;

        lastTelemetry = telemetry;
        telemetryText.text = telemetry;
    }

    private string BuildTelemetry()
    {
        string obstacleName = string.IsNullOrEmpty(perception.DetectedObject)
            ? "None"
            : perception.DetectedObject;
        bool obstacleDetected = perception.ObstacleDistance >= 0f;
        string obstacleDistance = obstacleDetected
            ? $"{perception.ObstacleDistance:F2} m"
            : "N/A";
        string obstacleAngle = obstacleDetected
            ? $"{perception.ObstacleAngle:+0.0;-0.0;0.0}°"
            : "N/A";
        string groundDistance =
            perception.GroundDetected && perception.GroundDistance >= 0f
                ? $"{perception.GroundDistance:F2} m"
                : "N/A";

        return
            $"Nearest Obstacle: {obstacleName}\n" +
            $"Distance: {obstacleDistance}\n" +
            $"Angle: {obstacleAngle}\n" +
            $"Free Space: {(perception.FreeSpaceClear ? "Clear" : "Blocked")}\n" +
            $"Ground: {(perception.GroundDetected ? "Detected" : "Not Detected")}\n" +
            $"Ground Distance: {groundDistance}\n" +
            $"Traversable: {(perception.GroundTraversable ? "Yes" : "No")}";
    }
}
