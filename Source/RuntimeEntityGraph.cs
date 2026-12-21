// Copyright (c) 2026 MindPort GmbH

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using VRBuilder.Core.Configuration.Modes;
using VRBuilder.Core.EntityOwners;

namespace VRBuilder.Core
{
    /// <summary>
    /// Internal contract implemented by entities which support a prepared runtime graph.
    /// </summary>
    internal interface IRuntimeEntity
    {
        bool IsRuntimeGraphPrepared { get; }

        IEntity[] RuntimeChildren { get; }

        void PrepareRuntimeGraph();
    }

    /// <summary>
    /// Internal contract implemented by collection data which can expose its owning entity's runtime snapshot.
    /// </summary>
    internal interface IRuntimeEntityCollectionData
    {
        bool IsRuntimeGraphPrepared { get; }

        IEntity[] RuntimeChildren { get; }

        void SetRuntimeChildren(IEntity[] children);
    }

    /// <summary>
    /// Prepares and provides access to the immutable structural snapshot used while a process is running.
    /// </summary>
    internal static class RuntimeEntityGraph
    {
        // Finish the entire snapshot before configuring anything. Keep Unity callbacks on the main thread.
        internal static IEnumerable PrepareForStart(IProcess process, IMode mode)
        {
            var slice = Stopwatch.StartNew();
            // Snapshot nodes are cheap; don't spend a frame on every 128 references.
            foreach (var _ in SnapshotGraph(process))
            {
                if (slice.ElapsedMilliseconds < 2) continue;
                yield return null;
                slice.Restart();
            }

            // Start the heavier Unity configuration callbacks with a fresh frame.
            yield return null;
            slice.Restart();
            int count = 0;
            foreach (var _ in ConfigureGraph(process, mode))
            {
                if (++count < 128 && slice.ElapsedMilliseconds < 2) continue;
                yield return null;
                count = 0;
                slice.Restart();
            }
        }

        private static IEnumerable<IEntity> SnapshotGraph(IEntity root)
        {
            var pending = new Stack<IEntity>();
            pending.Push(root);
            while (pending.Count != 0)
            {
                var entity = pending.Pop();
                if (entity is not IRuntimeEntity node || node.IsRuntimeGraphPrepared) continue;
                node.PrepareRuntimeGraph();
                var children = node.RuntimeChildren;
                for (int i = children.Length - 1; i >= 0; i--) pending.Push(children[i]);
                yield return entity;
            }
        }

        private static IEnumerable<IEntity> ConfigureGraph(IEntity entity, IMode mode)
        {
            // Split only the built-in containers. Steps, deferred conditions and custom overrides
            // must still receive their normal virtual Configure call.
            if (entity.GetType() != typeof(Process) && entity.GetType() != typeof(Chapter))
            {
                entity.Configure(mode);
                yield return entity;
                yield break;
            }

            foreach (var child in ((IRuntimeEntity)entity).RuntimeChildren)
            {
                child.Parent = entity;
                foreach (var configured in ConfigureGraph(child, mode)) yield return configured;
            }

            if (entity is Process process) process.ConfigureSelf(mode);
            else ((Chapter)entity).ConfigureSelf(mode);
            yield return entity;
        }

        /// <summary>
        /// Returns the prepared children when available. Direct custom collection-data implementations retain
        /// a live fallback, although that fallback is not allocation-free.
        /// </summary>
        public static IEntity[] GetChildren(IEntityCollectionData data)
        {
            if (data is IRuntimeEntityCollectionData runtimeData && runtimeData.IsRuntimeGraphPrepared)
            {
                return runtimeData.RuntimeChildren;
            }

            return data.GetChildren().ToArray();
        }
    }
}
