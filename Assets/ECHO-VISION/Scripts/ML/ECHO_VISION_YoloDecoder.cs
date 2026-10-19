using System;
using System.Collections.Generic;
using UnityEngine;

public readonly struct ECHO_VISION_YoloDetection
{
    public readonly int ClassId;
    public readonly string ClassName;
    public readonly float Confidence;
    public readonly float X1;
    public readonly float Y1;
    public readonly float X2;
    public readonly float Y2;

    public ECHO_VISION_YoloDetection(int classId, string className, float confidence,
        float x1, float y1, float x2, float y2)
    {
        ClassId = classId;
        ClassName = className;
        Confidence = confidence;
        X1 = x1;
        Y1 = y1;
        X2 = x2;
        Y2 = y2;
    }
}

public static class ECHO_VISION_YoloDecoder
{
    public const int InputSize = 256;
    public const int NumAnchors = 1344;
    public const int NumClasses = 80;
    public const float DefaultConfidenceThreshold = 0.25f;
    public const float DefaultIouThreshold = 0.45f;

    public static readonly string[] CocoNames =
    {
        "person", "bicycle", "car", "motorcycle", "airplane", "bus", "train", "truck", "boat",
        "traffic light", "fire hydrant", "stop sign", "parking meter", "bench", "bird", "cat",
        "dog", "horse", "sheep", "cow", "elephant", "bear", "zebra", "giraffe", "backpack",
        "umbrella", "handbag", "tie", "suitcase", "frisbee", "skis", "snowboard", "sports ball",
        "kite", "baseball bat", "baseball glove", "skateboard", "surfboard", "tennis racket",
        "bottle", "wine glass", "cup", "fork", "knife", "spoon", "bowl", "banana", "apple",
        "sandwich", "orange", "broccoli", "carrot", "hot dog", "pizza", "donut", "cake", "chair",
        "couch", "potted plant", "bed", "dining table", "toilet", "tv", "laptop", "mouse",
        "remote", "keyboard", "cell phone", "microwave", "oven", "toaster", "sink",
        "refrigerator", "book", "clock", "vase", "scissors", "teddy bear", "hair drier",
        "toothbrush"
    };

    // Output layout is [1, 4 + 80, 1344]: box rows then class score rows, anchors last.
    public static List<ECHO_VISION_YoloDetection> Decode(float[] output, float confidenceThreshold,
        float iouThreshold, out int candidateCount)
    {
        if (output == null)
            throw new ArgumentNullException(nameof(output));

        var expected = (4 + NumClasses) * NumAnchors;
        if (output.Length != expected)
            throw new ArgumentException(
                $"Expected {expected} output values for (1,{4 + NumClasses},{NumAnchors}), got {output.Length}.",
                nameof(output));

        var candidates = new List<ECHO_VISION_YoloDetection>();

        for (var anchor = 0; anchor < NumAnchors; anchor++)
        {
            var bestClass = 0;
            var bestScore = output[4 * NumAnchors + anchor];
            for (var c = 1; c < NumClasses; c++)
            {
                var score = output[(4 + c) * NumAnchors + anchor];
                if (score > bestScore)
                {
                    bestScore = score;
                    bestClass = c;
                }
            }

            if (bestScore < confidenceThreshold)
                continue;

            var cx = output[anchor];
            var cy = output[NumAnchors + anchor];
            var w = output[2 * NumAnchors + anchor];
            var h = output[3 * NumAnchors + anchor];

            candidates.Add(new ECHO_VISION_YoloDetection(
                bestClass,
                bestClass < CocoNames.Length ? CocoNames[bestClass] : "?",
                bestScore,
                (cx - w * 0.5f) / InputSize,
                (cy - h * 0.5f) / InputSize,
                (cx + w * 0.5f) / InputSize,
                (cy + h * 0.5f) / InputSize));
        }

        candidateCount = candidates.Count;
        candidates.Sort((a, b) => b.Confidence.CompareTo(a.Confidence));

        var kept = new List<ECHO_VISION_YoloDetection>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var suppressed = false;
            foreach (var selected in kept)
            {
                if (selected.ClassId != candidate.ClassId)
                    continue;

                if (IoU(selected, candidate) > iouThreshold)
                {
                    suppressed = true;
                    break;
                }
            }

            if (!suppressed)
                kept.Add(candidate);
        }

        return kept;
    }

    public static float IoU(ECHO_VISION_YoloDetection a, ECHO_VISION_YoloDetection b)
    {
        var interX1 = Mathf.Max(a.X1, b.X1);
        var interY1 = Mathf.Max(a.Y1, b.Y1);
        var interX2 = Mathf.Min(a.X2, b.X2);
        var interY2 = Mathf.Min(a.Y2, b.Y2);
        var interW = Mathf.Max(0f, interX2 - interX1);
        var interH = Mathf.Max(0f, interY2 - interY1);

        var intersection = interW * interH;
        var union = (a.X2 - a.X1) * (a.Y2 - a.Y1) + (b.X2 - b.X1) * (b.Y2 - b.Y1) - intersection;
        return union > 0f ? intersection / union : 0f;
    }
}
