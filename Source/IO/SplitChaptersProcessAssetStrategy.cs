using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using UnityEngine;
using VRBuilder.Core.Serialization;

namespace VRBuilder.Core.IO
{
    /// <summary>
    /// Asset strategy that saves the process as a list of chapter, then each chapter in a separate file.
    /// A manifest file is created as well.
    /// </summary>
    public class SplitChaptersProcessAssetStrategy : IProcessAssetStrategy
    {
        /// <inheritdoc/>
        public bool CreateManifest => true;

        /// <inheritdoc/>
        public IDictionary<string, byte[]> CreateSerializedProcessAssets(IProcess process, IProcessSerializer serializer)
        {
            Dictionary<string, byte[]> serializedAssets = new Dictionary<string, byte[]>();

            List<IChapter> chapterRefs = new List<IChapter>(process.Data.Chapters.Select(chapter => new ChapterRef(chapter)));
            List<IChapter> originalChapters = new List<IChapter>(process.Data.Chapters);

            try
            {
                process.Data.Chapters = chapterRefs;
                serializedAssets.Add(process.Data.Name, serializer.ProcessToByteArray(process));
            }
            catch(Exception ex)
            {
                Debug.LogError(ex.Message);
            }

            // Restore the process to the original state.
            process.Data.Chapters = originalChapters;

            foreach(IChapter chapter in process.Data.Chapters)
            {
                serializedAssets.Add($"Chapter-{chapter.ChapterMetadata.Guid}", serializer.ChapterToByteArray(chapter));
            }

            return serializedAssets;
        }

        /// <inheritdoc/>
        public IProcess GetProcessFromSerializedData(byte[] processData, IEnumerable<byte[]> additionalData, IProcessSerializer serializer)
        {
            return DeserializeAsync(processData, additionalData, serializer, false).GetAwaiter().GetResult();
        }

        internal async Task<IProcess> DeserializeAsync(byte[] processData, IEnumerable<byte[]> additionalData,
            IProcessSerializer serializer, bool yieldBetweenChapters)
        {
            IProcess process = serializer.ProcessFromByteArray(processData);
            Dictionary<Guid, IChapter> chaptersById = new Dictionary<Guid, IChapter>();
            foreach(byte[] data in additionalData)
            {
                IChapter chapter;
                if (yieldBetweenChapters && serializer.GetType() == typeof(NewtonsoftJsonProcessSerializerV4))
                {
                    chapter = await ((NewtonsoftJsonProcessSerializerV4)serializer).ChapterFromByteArrayAsync(data);
                }
                else
                {
                    if (yieldBetweenChapters) await Task.Yield();
                    chapter = serializer.ChapterFromByteArray(data);
                }
                Guid chapterId = chapter.ChapterMetadata.Guid;
                // Preserve the previous first-match behavior when chapter files contain duplicate IDs.
                if(chaptersById.ContainsKey(chapterId) == false)
                {
                    chaptersById.Add(chapterId, chapter);
                }
            }

            List<IChapter> deserializedChapters = new List<IChapter>();

            foreach(IChapter chapter in process.Data.Chapters)
            {
                chaptersById.TryGetValue(chapter.ChapterMetadata.Guid, out IChapter deserializedChapter);

                if(deserializedChapter == null)
                {
                    Debug.LogError($"Error loading the process. Could not find chapter with id: {chapter.ChapterMetadata.Guid}");
                }

                deserializedChapters.Add(deserializedChapter);
            }

            process.Data.Chapters = deserializedChapters;

            return process;
        }

        /// <summary>
        /// Chapter dummy class that only stores the metadata of the specified chapter.
        /// </summary>
        [Serializable]
        private class ChapterRef : Entity<Chapter.EntityData>, IChapter
        {
            [JsonConstructor]
            public ChapterRef()
            {
            }

            public ChapterRef(IChapter chapter)
            {
                SetId(chapter.Id);
                Data.Steps = new List<IStep>();
                ChapterMetadata = chapter.ChapterMetadata;
            }

            [DataMember]
            public ChapterMetadata ChapterMetadata { get; set; }

            IChapterData IDataOwner<IChapterData>.Data => Data;

        }
    }
}
