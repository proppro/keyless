namespace Keyless.Core;

/// <summary>Give a quiet microphone headroom in the speech detector. Keep the original PCM for ASR.</summary>
public sealed class QuietSpeech
{
    private float _peak;
    private bool _normalLevel;
    public const float NormalPeak = .025f;

    public static bool Normal(ReadOnlySpan<float> samples)
    {
        foreach (var sample in samples)
            if (Math.Abs(sample) >= NormalPeak) return true;
        return false;
    }

    public void PrepareDetectorFrame(Span<float> samples)
    {
        if (_normalLevel) return;
        const float target = NormalPeak;
        foreach (var sample in samples)
            _peak = Math.Max(_peak, Math.Abs(sample));
        if (_peak >= target) _normalLevel = true;
        if (_peak <= 0 || _normalLevel) return;
        float gain = Math.Min(16, target / _peak);
        for (int i = 0; i < samples.Length; ++i) samples[i] *= gain;
    }

    public static void LiftClip(Span<float> samples)
    {
        const float target = 0.125f;
        float peak = 0;
        foreach (var sample in samples)
        {
            peak = Math.Max(peak, Math.Abs(sample));
            if (peak >= NormalPeak) return;
        }
        if (peak <= 0) return;
        float gain = Math.Min(16, target / peak);
        for (int i = 0; i < samples.Length; ++i) samples[i] *= gain;
    }
}
