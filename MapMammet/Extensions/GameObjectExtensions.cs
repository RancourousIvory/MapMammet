using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using MapMammet.Classes;

namespace MapMammet.Extensions;

public static class GameObjectExtensions
{
    public static Vector2 GetMapPosition(this IGameObject obj) => new Vector2(obj.Position.X, obj.Position.Z) * DrawHelpers.GetMapScaleFactor();
}