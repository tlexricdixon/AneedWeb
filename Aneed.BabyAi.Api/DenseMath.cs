using ILGPU;
using ILGPU.Runtime;
using Microsoft.Extensions.Options;

namespace Aneed.BabyAi.Api;

public sealed class DenseMath : IDisposable
{
    private readonly Context? _context;
    private readonly Accelerator? _device;
    private readonly Action<Index1D,ArrayView<double>,ArrayView<double>,ArrayView<double>,int,int>? _kernel;
    private readonly object _gate = new();
    public string Provider => _device is null ? "cpu" : "cuda";
    public DenseMath(IOptions<BrainOptions> options, ILogger<DenseMath> logger)
    {
        if (!options.Value.PreferGpu) return;
        try
        {
            _context = Context.CreateDefault();
            _device = _context.Devices.First(d => d.AcceleratorType == AcceleratorType.Cuda).CreateAccelerator(_context);
            _kernel = _device.LoadAutoGroupedStreamKernel<Index1D,ArrayView<double>,ArrayView<double>,ArrayView<double>,int,int>(Kernel);
        }
        catch (Exception ex) { logger.LogWarning("CUDA unavailable ({Type}); using CPU",ex.GetType().Name); _device?.Dispose(); _context?.Dispose(); _device=null; _context=null; }
    }
    private static void Kernel(Index1D col,ArrayView<double> x,ArrayView<double> weights,ArrayView<double> result,int input,int output)
    {
        double value=result[col]; for(int i=0;i<input;i++) value+=x[i]*weights[i*output+col]; result[col]=value;
    }
    internal double[] Affine(double[] x,Layer layer,CancellationToken token)
    {
        var y=(double[])layer.Bias.Clone();
        if(_device is null)
        {
            for(int i=0;i<x.Length;i++) { token.ThrowIfCancellationRequested(); for(int j=0;j<y.Length;j++) y[j]+=x[i]*layer.Weights[i][j]; }
            return y;
        }
        lock(_gate)
        {
            token.ThrowIfCancellationRequested();
            using var input=_device.Allocate1D(x); using var weights=_device.Allocate1D(layer.Weights.SelectMany(row=>row).ToArray()); using var output=_device.Allocate1D(y);
            _kernel!(y.Length,input.View,weights.View,output.View,x.Length,y.Length); return output.GetAsArray1D();
        }
    }
    public void Dispose() { _device?.Dispose(); _context?.Dispose(); }
}
