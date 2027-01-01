using System;

namespace Sevo.Framework.Runtime
{
    internal static class GridRules
    {
        internal static float Advance(float stored, float consumed, float output, float seconds, float capacity) =>
            Math.Clamp(stored - consumed + output * seconds, 0, capacity);

        internal static bool Authorize(int requested, int allowed, out float pulse)
        {
            pulse = 0;
            if (allowed <= 0 || allowed > requested) return false;
            pulse = -allowed;
            return true;
        }
    }
}
