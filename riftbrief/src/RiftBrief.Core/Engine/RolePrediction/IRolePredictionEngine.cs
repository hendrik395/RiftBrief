namespace RiftBrief.Core.Engine.RolePrediction;

public interface IRolePredictionEngine
{
    RolePredictionResult Predict(IReadOnlyList<RolePredictionCandidate> candidates);
}
