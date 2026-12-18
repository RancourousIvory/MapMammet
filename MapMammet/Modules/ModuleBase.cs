using MapMammet.Classes;

namespace MapMammet.Modules;

public abstract class ModuleBase
{
    public abstract bool ProcessMarker(MarkerInfo markerInfo);
}