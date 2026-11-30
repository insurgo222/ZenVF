namespace ZenVF.Interop;

public interface ISmuController
{
    uint? RestoreTarget { get; }
    SmuWriteResult SetFMaxCeiling(uint ceilingFMax);
    SmuWriteResult RestoreFMax();
}
