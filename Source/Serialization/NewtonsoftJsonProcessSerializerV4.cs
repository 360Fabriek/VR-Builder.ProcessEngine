// Copyright (c) 2013-2019 Innoactive GmbH
// Licensed under the Apache License, Version 2.0
// Modifications copyright (c) 2021-2026 MindPort GmbH

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using VRBuilder.Core.Behaviors;
using VRBuilder.Core.Configuration.Modes;
using VRBuilder.Core.EntityOwners;
using VRBuilder.Core.Serialization.NewtonsoftJson;

namespace VRBuilder.Core.Serialization
{
    /// <summary>
    /// Improved version of the NewtonsoftJsonProcessSerializer, which now flattens nested subchapters.
    /// </summary>
    public class NewtonsoftJsonProcessSerializerV4 : NewtonsoftJsonProcessSerializer
    {
        /// <inheritdoc/>
        public override string Name { get; } = "Newtonsoft Json Importer v4";

        protected override int Version { get; } = 4;

        /// <inheritdoc/>
        public override IProcess ProcessFromByteArray(byte[] data)
        {
            string stringData = new UTF8Encoding().GetString(data);
            JObject dataObject = JsonConvert.DeserializeObject<JObject>(stringData, ProcessSerializerSettings);

            // Check if process was serialized with a previous version.
            int version = dataObject.GetValue("$serializerVersion").ToObject<int>();
            if (version == 1)
            {
                return base.ProcessFromByteArray(data);
            }
            if (version == 2)
            {
                return new ImprovedNewtonsoftJsonProcessSerializer().ProcessFromByteArray(data);
            }
            if (version == 3)
            {
                return new NewtonsoftJsonProcessSerializerV3().ProcessFromByteArray(data);
            }

            ProcessWrapper wrapper = Deserialize<ProcessWrapper>(data, ProcessSerializerSettings);
            return wrapper.GetProcess();
        }

        /// <inheritdoc/>
        public override byte[] ProcessToByteArray(IProcess process)
        {
            ProcessWrapper wrapper = new ProcessWrapper(process);
            byte[] bytes = null;

            try
            {
                JObject jObject = JObject.FromObject(wrapper, JsonSerializer.Create(ProcessSerializerSettings));
                jObject.Add("$serializerVersion", Version);
                bytes = new UTF8Encoding().GetBytes(jObject.ToString());
            }
            catch (Exception ex)
            {
                Debug.LogError(ex.Message);
            }

            try
            {
                // Undo the temporary graph changes applied for serialization.
                wrapper.GetProcess();
            }
            finally
            {
                wrapper.RestoreSelectedSteps();
            }

            return bytes;
        }

        /// <inheritdoc/>
        public override IChapter ChapterFromByteArray(byte[] data)
        {
            string stringData = new UTF8Encoding().GetString(data);
            JObject dataObject = JsonConvert.DeserializeObject<JObject>(stringData, ProcessSerializerSettings);

            // Check if process was serialized with version 1
            int version = dataObject.GetValue("$serializerVersion").ToObject<int>();
            if (version == 1)
            {
                return base.ChapterFromByteArray(data);
            }
            if (version == 2)
            {
                return new ImprovedNewtonsoftJsonProcessSerializer().ChapterFromByteArray(data);
            }
            if (version == 3)
            {
                return new NewtonsoftJsonProcessSerializerV3().ChapterFromByteArray(data);
            }

            ChapterWrapper wrapper = Deserialize<ChapterWrapper>(data, ProcessSerializerSettings);
            return wrapper.GetChapter();
        }

        internal async Task<IChapter> ChapterFromByteArrayAsync(byte[] data)
        {
            // Only tokenize on the worker. Constructors and converters can access Unity.
            JObject root = await Task.Run(() => JObject.Parse(Encoding.UTF8.GetString(data)));
            if ((int?)root["$serializerVersion"] != Version ||
                root["SubChapters"]?["$values"] is not JArray subChapters ||
                root["Steps"]?["$values"] is not JArray steps)
            {
                return ChapterFromByteArray(data);
            }

            // Keep the wrapper and list IDs registered before resolving individual items.
            subChapters.Replace(new JArray());
            steps.Replace(new JArray());
            JToken chapter = root["Chapter"];
            root.Remove("Chapter");
            var serializer = JsonSerializer.CreateDefault(ProcessSerializerSettings);
            serializer.ReferenceResolver = new ChapterReferences();
            var wrapper = root.ToObject<ChapterWrapper>(serializer);
            await ReadItemsAsync(subChapters, wrapper.SubChapters, serializer);
            await ReadItemsAsync(steps, wrapper.Steps, serializer);
            wrapper.Chapter = chapter.ToObject<IChapter>(serializer);
            return wrapper.GetChapter();
        }

        private static async Task ReadItemsAsync<T>(JArray items, List<T> destination, JsonSerializer serializer)
        {
            var slice = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < items.Count; i++)
            {
                destination.Add(items[i].ToObject<T>(serializer));
                if (slice.ElapsedMilliseconds >= 2)
                {
                    await Task.Yield();
                    slice.Restart();
                }
            }
        }

        // Newtonsoft's default resolver forgets $id entries between ToObject calls.
        private sealed class ChapterReferences : IReferenceResolver
        {
            private readonly Dictionary<string, object> objects = new Dictionary<string, object>();

            public void AddReference(object context, string reference, object value) => objects.Add(reference, value);
            public object ResolveReference(object context, string reference) => objects[reference];
            public bool IsReferenced(object context, object value) => throw new NotSupportedException();
            public string GetReference(object context, object value) => throw new NotSupportedException();
        }

        /// <inheritdoc/>
        public override byte[] ChapterToByteArray(IChapter chapter)
        {
            ChapterWrapper wrapper = new ChapterWrapper(chapter);
            byte[] bytes = null;

            try
            {
                JObject jObject = JObject.FromObject(wrapper, JsonSerializer.Create(ProcessSerializerSettings));
                jObject.Add("$serializerVersion", Version);
                bytes = new UTF8Encoding().GetBytes(jObject.ToString());
            }
            catch (Exception ex)
            {
                Debug.LogError(ex.Message);
            }

            try
            {
                // Undo the temporary graph changes applied for serialization.
                wrapper.GetChapter();
            }
            finally
            {
                wrapper.RestoreSelectedSteps();
            }

            return bytes;
        }

        [Serializable]
        private class ChapterWrapper : Wrapper
        {
            [DataMember]
            public List<IChapter> SubChapters = new List<IChapter>();

            [DataMember]
            public List<IStep> Steps = new List<IStep>();

            [DataMember]
            public IChapter Chapter;

            public ChapterWrapper()
            {
            }

            public ChapterWrapper(IChapter chapter)
            {
                // Set LastSelectedStep to null, to prevent it needlessly serializing a full step tree.
                ClearLastSelectedStep(chapter);

                Steps.AddRange(GetSteps(chapter));
                SubChapters.AddRange(GetSubChapters(chapter));

                foreach (IStep step in Steps)
                {
                    foreach (ITransition transition in step.Data.Transitions.Data.Transitions)
                    {
                        IStep targetStep = transition.Data.TargetStepReference.Entity;
                        if (targetStep != null)
                        {
                            transition.Data.TargetStepReference.Set(new StepRef() { StepMetadata = new StepMetadata() { Guid = targetStep.StepMetadata.Guid } });
                        }
                    }
                }

                foreach (IChapter subChapter in SubChapters)
                {
                    // Set LastSelectedStep to null, to prevent it needlessly serializing a full step tree.
                    ClearLastSelectedStep(subChapter);

                    List<IStep> stepRefs = new List<IStep>();
                    foreach (IStep step in subChapter.Data.Steps)
                    {
                        IStep stepRef = new StepRef() { StepMetadata = new StepMetadata() { Guid = step.StepMetadata.Guid } };
                        stepRefs.Add(stepRef);

                        if (subChapter.Data.FirstStep != null && subChapter.Data.FirstStep.StepMetadata.Guid == stepRef.StepMetadata.Guid)
                        {
                            subChapter.Data.FirstStep = stepRef;
                        }
                    }

                    subChapter.Data.Steps = stepRefs;
                }

                Chapter = chapter;
            }

            public IChapter GetChapter()
            {
                RestoreSteps(Steps, SubChapters);
                return Chapter;
            }
        }

        [Serializable]
        private class ProcessWrapper : Wrapper
        {
            [DataMember]
            public List<IChapter> SubChapters = new List<IChapter>();

            [DataMember]
            public List<IStep> Steps = new List<IStep>();

            [DataMember]
            public IProcess Process;

            public ProcessWrapper()
            {
            }

            public ProcessWrapper(IProcess process)
            {
                foreach (IChapter chapter in process.Data.Chapters)
                {
                    // Set LastSelectedStep to null, to prevent it needlessly serializing a full step tree.
                    ClearLastSelectedStep(chapter);

                    Steps.AddRange(GetSteps(chapter));
                    SubChapters.AddRange(GetSubChapters(chapter));
                }

                foreach (IStep step in Steps)
                {
                    foreach (ITransition transition in step.Data.Transitions.Data.Transitions)
                    {
                        IStep targetStep = transition.Data.TargetStepReference.Entity;
                        if (targetStep != null)
                        {
                            transition.Data.TargetStepReference.Set(new StepRef() { StepMetadata = new StepMetadata() { Guid = targetStep.StepMetadata.Guid } });
                        }
                    }
                }

                foreach (IChapter subChapter in SubChapters)
                {
                    // Set LastSelectedStep to null, to prevent it needlessly serializing a full step tree.
                    ClearLastSelectedStep(subChapter);

                    List<IStep> stepRefs = new List<IStep>();
                    foreach (IStep step in subChapter.Data.Steps)
                    {
                        IStep stepRef = new StepRef() { StepMetadata = new StepMetadata() { Guid = step.StepMetadata.Guid } };
                        stepRefs.Add(stepRef);

                        if (subChapter.Data.FirstStep != null && subChapter.Data.FirstStep.StepMetadata.Guid == stepRef.StepMetadata.Guid)
                        {
                            subChapter.Data.FirstStep = stepRef;
                        }
                    }

                    subChapter.Data.Steps = stepRefs;
                }

                Process = process;
            }

            public IProcess GetProcess()
            {
                RestoreSteps(Steps, SubChapters);
                return Process;
            }
        }

        private class Wrapper
        {
            [JsonIgnore]
            private readonly Dictionary<IChapter, IStep> selectedSteps = new Dictionary<IChapter, IStep>();

            protected static void RestoreSteps(List<IStep> steps, List<IChapter> subChapters)
            {
                if (steps.Count == 0 && subChapters.Count == 0) return;

                // Transitions use entity IDs, but nested chapters use metadata GUIDs.
                // Keep the first match for legacy graphs containing duplicate IDs.
                var byId = new Dictionary<Guid, IStep>(steps.Count);
                var byGuid = new Dictionary<Guid, IStep>(subChapters.Count == 0 ? 0 : steps.Count);
                foreach (IStep step in steps)
                {
                    byId.TryAdd(step.Id, step);
                    if (subChapters.Count != 0) byGuid.TryAdd(step.StepMetadata.Guid, step);
                }

                foreach (IStep step in steps)
                {
                    foreach (ITransition transition in step.Data.Transitions.Data.Transitions)
                    {
                        var reference = transition.Data.TargetStepReference;
                        if (reference.Entity != null && reference.Entity is not StepRef) continue;
                        byId.TryGetValue(reference.Id, out IStep target);
                        reference.Set(target);
                    }
                }

                foreach (IChapter chapter in subChapters)
                {
                    var restored = new List<IStep>(chapter.Data.Steps.Count);
                    foreach (IStep stepRef in chapter.Data.Steps)
                    {
                        Guid guid = stepRef.StepMetadata.Guid;
                        byGuid.TryGetValue(guid, out IStep step);
                        restored.Add(step);
                        if (chapter.Data.FirstStep?.StepMetadata.Guid == guid)
                        {
                            chapter.Data.FirstStep = step;
                        }
                    }
                    chapter.Data.Steps = restored;
                }
            }

            protected void ClearLastSelectedStep(IChapter chapter)
            {
                if (!selectedSteps.ContainsKey(chapter))
                {
                    selectedSteps.Add(chapter, chapter.ChapterMetadata.LastSelectedStep);
                }

                chapter.ChapterMetadata.LastSelectedStep = null;
            }

            public void RestoreSelectedSteps()
            {
                foreach (KeyValuePair<IChapter, IStep> selection in selectedSteps)
                {
                    selection.Key.ChapterMetadata.LastSelectedStep = selection.Value;
                }

                selectedSteps.Clear();
            }

            protected IEnumerable<IStep> GetSteps(IChapter chapter)
            {
                List<IStep> steps = new List<IStep>();

                steps.AddRange(chapter.Data.Steps);

                IEnumerable<IChapter> subChapters = chapter.Data.Steps.SelectMany(step => step.Data.Behaviors.Data.Behaviors.Where(behavior => behavior.Data is IEntityCollectionData<IChapter>))
                    .Select(behavior => behavior.Data)
                    .Cast<IEntityCollectionData<IChapter>>()
                    .SelectMany(behavior => behavior.GetChildren());

                foreach (IChapter subChapter in subChapters)
                {
                    steps.AddRange(GetSteps(subChapter));
                }

                return steps;
            }

            protected IEnumerable<IChapter> GetSubChapters(IChapter chapter)
            {
                List<IChapter> subChapters = new List<IChapter>();

                foreach (IStep step in chapter.Data.Steps)
                {
                    foreach (IBehavior behavior in step.Data.Behaviors.Data.Behaviors)
                    {
                        if (behavior.Data is IEntityCollectionData<IChapter> data)
                        {
                            subChapters.InsertRange(0, data.GetChildren());

                            foreach (IChapter subChapter in data.GetChildren())
                            {
                                subChapters.InsertRange(0, GetSubChapters(subChapter));
                            }
                        }
                    }
                }

                return subChapters;
            }

            [Serializable]
            public class StepRef : IStep
            {
                IData IDataOwner.Data { get; } = null;

                IStepData IDataOwner<IStepData>.Data { get; } = null;

                public ILifeCycle LifeCycle { get; } = null;

                [JsonIgnore]
                public Guid Id => StepMetadata?.Guid ?? Guid.Empty;

                public void RegenerateId()
                {
                    throw new NotImplementedException();
                }

                public IStageProcess GetActivatingProcess()
                {
                    throw new NotImplementedException();
                }

                public IStageProcess GetActiveProcess()
                {
                    throw new NotImplementedException();
                }

                public IStageProcess GetDeactivatingProcess()
                {
                    throw new NotImplementedException();
                }

                public void Configure(IMode mode)
                {
                    throw new NotImplementedException();
                }

                public void Update()
                {
                    throw new NotImplementedException();
                }

                public IStageProcess GetAbortingProcess()
                {
                    throw new NotImplementedException();
                }

                public StepMetadata StepMetadata { get; set; }
                [JsonIgnore]
                public IEntity Parent { get; set; }
            }
        }
    }
}
