using System.Numerics;
using System.Text;
using System.Text.Json;

namespace NovaDesktop;

// CPU inference for the small decoder exported by training/train.py.
internal sealed class MynoTinyModel
{
    private sealed record Config(int Width, int Heads, int Layers, int Context);
    private sealed record Export(Config Config, Dictionary<string, float[]> Weights);
    private readonly Config config;
    private readonly Dictionary<string, float[]> w;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private MynoTinyModel(Export data)
    {
        config = data.Config;
        w = data.Weights;
        if (config.Width < 1 || config.Width > 512 || config.Heads < 1 ||
            config.Width % config.Heads != 0 || config.Layers is < 1 or > 12 ||
            config.Context is < 8 or > 2048) throw new InvalidDataException("Invalid MYNO model configuration.");
    }

    public static MynoTinyModel Load(string path) =>
        new(JsonSerializer.Deserialize<Export>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("Invalid MYNO model."));

    private static float Dot(float[] a, int offset, float[] b)
    {
        int i = 0, size = Vector<float>.Count;
        var sum = Vector<float>.Zero;
        for (; i <= b.Length - size; i += size)
            sum += new Vector<float>(a, offset + i) * new Vector<float>(b, i);
        float result = Vector.Sum(sum);
        for (; i < b.Length; i++) result += a[offset + i] * b[i];
        return result;
    }

    private float[] Linear(string name, float[] x)
    {
        var weight = w[name + ".weight"];
        var bias = w[name + ".bias"];
        var result = new float[bias.Length];
        for (int i = 0; i < result.Length; i++) result[i] = bias[i] + Dot(weight, i * x.Length, x);
        return result;
    }

    private float[] Norm(string name, float[] x)
    {
        var weight = w[name + ".weight"];
        var bias = w[name + ".bias"];
        float mean = x.Average(), variance = 0;
        foreach (float v in x) variance += (v - mean) * (v - mean);
        float scale = 1 / MathF.Sqrt(variance / x.Length + 0.00001f);
        var result = new float[x.Length];
        for (int i = 0; i < x.Length; i++) result[i] = (x[i] - mean) * scale * weight[i] + bias[i];
        return result;
    }

    private static void Add(float[] x, float[] y)
    {
        for (int i = 0; i < x.Length; i++) x[i] += y[i];
    }

    public string Generate(string prompt, int maxTokens, CancellationToken token)
    {
        int d = config.Width, heads = config.Heads, hd = d / heads, context = config.Context;
        var keys = Enumerable.Range(0, config.Layers).Select(_ => new float[context * d]).ToArray();
        var values = Enumerable.Range(0, config.Layers).Select(_ => new float[context * d]).ToArray();
        float[] Step(int id, int pos)
        {
            token.ThrowIfCancellationRequested();
            var x = new float[d];
            for (int i = 0; i < d; i++) x[i] = w["token.weight"][id * d + i] + w["position.weight"][pos * d + i];
            for (int layer = 0; layer < config.Layers; layer++)
            {
                string prefix = "blocks." + layer + ".";
                var qkv = Linear(prefix + "qkv", Norm(prefix + "norm1", x));
                Array.Copy(qkv, d, keys[layer], pos * d, d);
                Array.Copy(qkv, 2 * d, values[layer], pos * d, d);
                var attention = new float[d];
                for (int h = 0; h < heads; h++)
                {
                    var scores = new float[pos + 1];
                    float peak = float.NegativeInfinity;
                    for (int t = 0; t <= pos; t++)
                    {
                        float score = 0;
                        for (int j = 0; j < hd; j++) score += qkv[h * hd + j] * keys[layer][t * d + h * hd + j];
                        scores[t] = score / MathF.Sqrt(hd);
                        peak = MathF.Max(peak, scores[t]);
                    }
                    float total = 0;
                    for (int t = 0; t <= pos; t++) { scores[t] = MathF.Exp(scores[t] - peak); total += scores[t]; }
                    for (int t = 0; t <= pos; t++)
                        for (int j = 0; j < hd; j++)
                            attention[h * hd + j] += scores[t] / total * values[layer][t * d + h * hd + j];
                }
                Add(x, Linear(prefix + "out", attention));
                var hidden = Linear(prefix + "fc", Norm(prefix + "norm2", x));
                for (int i = 0; i < hidden.Length; i++)
                {
                    float v = hidden[i];
                    hidden[i] = 0.5f * v * (1 + MathF.Tanh(0.79788456f * (v + 0.044715f * v * v * v)));
                }
                Add(x, Linear(prefix + "proj", hidden));
            }
            return Linear("head", Norm("norm", x));
        }

        var input = new[] { 256 }.Concat(Encoding.UTF8.GetBytes("User: " + prompt + "\nAssistant:").Select(b => (int)b)).ToList();
        if (input.Count > context - 1) input = input.TakeLast(context - 1).ToList();
        int position = 0;
        float[] logits = [];
        foreach (int id in input) logits = Step(id, position++);
        var output = new List<byte>();
        for (int n = 0; n < Math.Clamp(maxTokens, 1, 512); n++)
        {
            var top = Enumerable.Range(0, 258).Where(i => i != 256).OrderByDescending(i => logits[i]).Take(12).ToArray();
            var probabilities = top.Select(i => MathF.Exp((logits[i] - logits[top[0]]) / 0.75f)).ToArray();
            double pick = Random.Shared.NextDouble() * probabilities.Sum();
            int next = top[0];
            for (int i = 0; i < top.Length; i++) { pick -= probabilities[i]; if (pick <= 0) { next = top[i]; break; } }
            if (next == 257) break;
            output.Add((byte)next);
            if (position >= context)
            {
                input.Add(next);
                input = input.TakeLast(context / 2).ToList();
                position = 0;
                foreach (int id in input) logits = Step(id, position++);
                continue;
            }
            input.Add(next);
            logits = Step(next, position++);
        }
        return Encoding.UTF8.GetString(output.ToArray()).Trim();
    }
}
