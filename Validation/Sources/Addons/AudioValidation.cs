using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;
using UnityEngine;
using static LiteQuark.Editor.BundleFixtures;

namespace LiteQuark.Editor
{
    internal sealed partial class AddonsValidationRunner : BundleValidation
    {
        private static async UniTask Audio()
        {
            using var content = new AssetScope();
            var system = new AudioSystem();
            var pause = AudioListener.pause;
            await system.Initialize();
            try
            {
                var id = system.PlaySound(AudioPath, true);
                var sound = system.GetAudio(id);
                await DriveAssetsUntil(() => sound.IsLoaded, "Real clip delivery");
                var carrier = sound.Carrier;
                Check(carrier != null && sound.Source.clip != null, "Loaded sound owns a real carrier and clip.");
                system.PauseAllAudio();
                var lateId = system.PlaySound(AudioPath, true);
                var late = system.GetAudio(lateId);
                await DriveAssetsUntil(() => late.IsLoaded, "Clip delivery during listener pause");
                system.Tick(0);
                Check(system.GetAudio(id) == sound && sound.Carrier == carrier && system.GetAudio(lateId) == late,
                    "Both the paused source and a clip delivered during listener pause survive a tick.");
                late.Stop();
                system.Tick(0);
                var replacement = system.PlaySound(AudioPath, limit: 2);
                Check(system.GetAudio(lateId) == null && late.Carrier == null && replacement != 0,
                    "Direct stop during listener pause releases the carrier and its playback slot on the next tick.");
                system.StopAudio(replacement);
                system.ResumeAllAudio();
                Check(sound.Source.isPlaying, "Resume continues the same looping source.");
                sound.Pause();
                system.Tick(0);
                Check(system.GetAudio(id) == sound, "Pausing one source also prevents natural-end cleanup.");
                sound.Resume();
                system.StopAudio(id);
                system.StopAudio(id);
                system.Tick(0);
                LiteRuntime.ObjectPool.RemoveUnusedPools();
                Check(sound.Carrier == null && content.Content.Refs("audio.ab") == 0, "Repeated stop releases the clip and carrier.");
                content.Content.Assets.UnloadUnusedAssets();
                var stoppedId = system.PlayMusic(AudioPath);
                var stopped = system.GetAudio(stoppedId);
                Check(!stopped.IsLoaded, "Stop is requested before clip delivery.");
                using (var sharedClip = LiteRuntime.Asset.LoadAssetHandle<AudioClip>(AudioPath))
                {
                    system.StopAudio(stoppedId);
                    await DriveAssetsUntil(() => sharedClip.IsDone, "Shared clip delivery before the cleanup tick");
                    Check(sharedClip.Result != null && (stopped.Source == null || !stopped.Source.isPlaying),
                        "The shared clip loads without starting playback for the stopped request.");
                }
                system.Tick(0);
                Check(system.GetAudio(stoppedId) == null && stopped.Carrier == null && content.Content.Refs("audio.ab") == 0,
                    "The queued stop releases the clip and carrier.");
                content.Content.Assets.UnloadUnusedAssets();
                var pending = system.GetAudio(system.PlayMusic(AudioPath));
                var independent = content.Content.Asset<AudioClip>(AudioPath);
                Check(!pending.IsLoaded, "Replacement play is awaiting the shared clip.");
                system.PauseAllAudio();
                await system.DisposeAsync();
                await DriveAssetsUntil(() => independent.IsDone && carrier == null, "Clip settles and audio carrier is destroyed");
                Check(independent.Result != null && !pending.IsLoaded && pending.Carrier == null && AudioListener.pause == pause,
                    "Late delivery remains with the independent owner and shutdown restores listener pause.");
            }
            finally { await system.DisposeAsync(); AudioListener.pause = pause; }
        }
    }
}
