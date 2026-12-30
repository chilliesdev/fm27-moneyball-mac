using System;

namespace FM27MoneyballButton;

// Requests made now cause callbacks on later frames. Back off for more than
// one frame after a miss and rebuild throughput gradually as FM catches up.
internal sealed class FrameBudget
{
    private double _scale=.4;
    private int _recovery;
    private double _interval=1.0/30;
    private double _excess;
    private int _retrySeconds;

    // Sending a shared player request is cheap. The callbacks still run on
    // the game thread, so limit their size independently of dispatch time.
    internal static int FieldLimit(double ms,int rowSize) =>
        Math.Clamp((int)(ms*92),rowSize,ms>1.5?4*rowSize:2*rowSize);

    internal int RetryDelay(int pending, bool clockChanged)
    {
        if (clockChanged || pending == 0) _retrySeconds=0;
        if (pending == 0) return 0;
        return _retrySeconds=Math.Clamp(_retrySeconds*2,15,240);
    }

    // A single player's statistics are requested together. Charge a batch
    // that crossed the deadline against subsequent frames, up to two slices.
    internal void Finish(double allowedMs, double spentMs)
    {
        if (spentMs>allowedMs) _excess=Math.Min(2*allowedMs,spentMs-allowedMs);
    }

    internal double Next(double seconds, bool initial, bool foreground)
    {
        // Track faster displays without treating a long frame as a new target.
        if(seconds>=.005 && seconds<.038)
            _interval+=.08*(seconds-_interval);
        double target=Math.Min(_interval,1.0/30);
        bool slow=seconds>target*1.12+.001;
        if(slow)
        {
            _scale=Math.Max(.18,_scale*.55);
            _recovery=8;
        }
        else if(_recovery>0)_recovery--;
        else _scale=Math.Min(1,_scale+.015);
        // Expand only the first scan on stable frames. Drop the extra
        // allowance immediately on a miss or a foreground profile read.
        bool fast=initial && !foreground && _recovery==0;
        double cap=foreground?.45:initial?1.45:1.35;
        double slice=Math.Min(cap,target*45)*_scale;
        if(fast) slice+=Math.Min(1.65,target*50)*Math.Max(0,(_scale-.6)/.4);
        double repay=Math.Min(_excess,slice);
        _excess-=repay;
        return slice-repay;
    }
}
