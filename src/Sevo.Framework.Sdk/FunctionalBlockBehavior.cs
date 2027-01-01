namespace Sevo.Framework.Sdk
{
    /// <summary>Callbacks for one live placement of a functional block.</summary>
    public abstract class FunctionalBlockBehavior
    {
        /// <summary>Called when the placement begins its live lifetime.</summary>
        public virtual void OnSpawn() { }

        /// <summary>Called after spawn when this placement was loaded.</summary>
        public virtual void OnLoad() { }

        /// <summary>Called when the requested sustained input changes. Input begins off.</summary>
        public virtual void OnSustainedInput(bool active) { }

        /// <summary>Called when a linked momentary source (such as a push button) emits a pulse.</summary>
        public virtual void OnPulseInput() { }

        /// <summary>Called when a linked analog source (such as a 3D slider/lever) updates its 0..1 normalized value.</summary>
        public virtual void OnAnalogInput(float normalizedValue) { }

        /// <summary>Called when a player manually activates this block with AllowManualActivation enabled.</summary>
        public virtual void OnManualActivate(float localHitX, float localHitY, float localHitZ) { }

        public virtual void OnHealthUpdated(float damage, byte previous, byte current) { }
        public virtual void OnEntityIsGameplayDestroyed(bool destroyed) { }

        /// <summary>Called when this behavior is released, including after a callback fails.</summary>
        public virtual void OnDespawn() { }
    }
}
