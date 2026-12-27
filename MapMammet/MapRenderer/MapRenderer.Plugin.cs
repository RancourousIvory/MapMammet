using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using MapMammet.Classes;

namespace MapMammet.MapRenderer;

public partial class MapRenderer
{
    // Markers that other plugins added over IPC.
    private unsafe void DrawPluginMarkers()
    {
        if (!System.SystemConfig.ShowPluginMarkers) return;

        foreach (var marker in System.IpcController.Markers.ForMap(AgentMap.Instance()->SelectedMapId)) {
            if (System.SystemConfig.HiddenMarkerSources.Contains(marker.Source)) continue;

            DrawHelpers.DrawMapMarker(new MarkerInfo
            {
                Position = (marker.Position * DrawHelpers.GetMapScaleFactor() + DrawHelpers.GetCombinedOffsetVector()) * Scale,
                Offset = DrawPosition,
                Scale = Scale,
                IconId = marker.IconId,
                Radius = marker.Radius,
                RadiusColor = System.SystemConfig.AreaColor,
                RadiusOutlineColor = System.SystemConfig.AreaOutlineColor,
                PrimaryText = () => marker.Title,
                SecondaryText = () => marker.Detail,
            });
        }
    }
}
