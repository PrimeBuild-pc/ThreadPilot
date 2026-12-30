namespace ThreadPilot.Models
{
    /// <summary>Disk and network rates of one process, in bytes per second. A null rate was not measured.</summary>
    public sealed record ProcessIo(
        double? DiskRead,
        double? DiskWrite,
        double? NetReceive,
        double? NetSend,
        IReadOnlyList<double> DiskHistory)
    {
        public double? DiskTotal => this.DiskRead + this.DiskWrite;

        public double? NetTotal => this.NetReceive + this.NetSend;
    }
}
