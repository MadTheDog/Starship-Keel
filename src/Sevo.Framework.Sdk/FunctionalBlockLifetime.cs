using System;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Sevo.Framework.Runtime")]
[assembly: InternalsVisibleTo("Sevo.Framework.Tests")]

namespace Sevo.Framework.Sdk
{
    // The runtime dispatches each placement's lifetime on its game thread.
    internal sealed class FunctionalBlockLifetime<TContext> where TContext : class
    {
        private enum Stage { Waiting, Starting, Running, Stopped }

        private readonly TContext context;
        private readonly Func<TContext, FunctionalBlockBehavior> factory;
        private readonly Action<Exception> report;
        private FunctionalBlockBehavior? behavior;
        private Stage stage;
        private bool active;
        private bool requestedActive;
        private bool dispatching;

        internal FunctionalBlockBehavior? Behavior => stage == Stage.Running ? behavior : null;

        internal FunctionalBlockLifetime(TContext context, Func<TContext, FunctionalBlockBehavior> factory,
            Action<Exception> report)
        {
            this.context = context;
            this.factory = factory;
            this.report = report;
        }

        internal void Start(bool fromLoad)
        {
            if (stage != Stage.Waiting) return;
            stage = Stage.Starting;
            Dispatch(() =>
            {
                behavior = factory(context) ?? throw new InvalidOperationException("The functional block factory returned no behavior.");
                if (stage == Stage.Stopped) return;
                behavior.OnSpawn();
                if (stage == Stage.Stopped) return;
                if (fromLoad) behavior.OnLoad();
                if (stage != Stage.Stopped) stage = Stage.Running;
            });
        }

        internal void SetSustainedInput(bool value)
        {
            if (stage != Stage.Running) return;
            requestedActive = value;
            if (dispatching || active == value) return;

            Dispatch(() =>
            {
                // A callback can change its native links. Deliver the resulting level after it returns.
                while (stage == Stage.Running && active != requestedActive)
                {
                    active = requestedActive;
                    behavior!.OnSustainedInput(active);
                }
            });
        }

        internal void HealthUpdated(float damage, byte previous, byte current)
        {
            if (stage == Stage.Running && !dispatching && behavior != null)
                Dispatch(() => behavior!.OnHealthUpdated(damage, previous, current));
        }

        internal void GameplayDestroyed(bool destroyed)
        {
            if (stage == Stage.Running && !dispatching && behavior != null)
                Dispatch(() => behavior!.OnEntityIsGameplayDestroyed(destroyed));
        }

        internal void EmitPulseInput()
        {
            if (stage != Stage.Running || dispatching || behavior == null) return;
            Dispatch(() => behavior!.OnPulseInput());
        }

        internal void SetAnalogInput(float normalizedValue)
        {
            if (stage != Stage.Running || dispatching || behavior == null || !float.IsFinite(normalizedValue)) return;
            float clamped = normalizedValue < 0f ? 0f : (normalizedValue > 1f ? 1f : normalizedValue);
            Dispatch(() => behavior!.OnAnalogInput(clamped));
        }

        internal void NotifyManualActivate(float localX, float localY, float localZ)
        {
            if (stage != Stage.Running || dispatching || behavior == null) return;
            Dispatch(() => behavior!.OnManualActivate(localX, localY, localZ));
        }

        internal void Stop()
        {
            if (stage == Stage.Stopped) return;
            stage = Stage.Stopped;
            if (!dispatching) Cleanup();
        }

        private void Dispatch(Action callback)
        {
            dispatching = true;
            try { callback(); }
            catch (Exception exception)
            {
                stage = Stage.Stopped;
                Report(exception);
            }
            finally
            {
                dispatching = false;
                if (stage == Stage.Stopped) Cleanup();
            }
        }

        private void Cleanup()
        {
            var released = behavior;
            behavior = null;
            if (released == null) return;

            if (active)
            {
                active = false;
                try { released.OnSustainedInput(false); }
                catch (Exception exception) { Report(exception); }
            }
            try { released.OnDespawn(); }
            catch (Exception exception) { Report(exception); }
        }

        private void Report(Exception exception)
        {
            try { report(exception); }
            catch (Exception) { /* A diagnostics failure must not interrupt native dispatch or cleanup. */ }
        }
    }
}
