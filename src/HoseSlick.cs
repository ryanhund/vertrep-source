using System;
using System.Runtime.Serialization;
using SeaPower;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HelicopterLoading
{
    /// <summary>
    /// A small oil slick where a dropped HIFR hose hits the sea (owner, 30 Nov: "a little oil slick centered around where
    /// the hose touches the water like when a ship sinks"). Cosmetic. It's the game's own sinking-ship slick
    /// (effects/damage/emitters/OilSlick_Medium, every ship's OilSlickEffect), shrunk by HoseSlickScale.
    ///
    /// The game pools its effects by prefab, so shrinking the shared prefab would also shrink every sinking ship's slick.
    /// The mod clones the prefab once, scales the clone's particles, and spawns the clone through the game's
    /// EffectsManager like any effect (its own pool, the game's world-space and auto-destroy handling).
    /// </summary>
    internal static class HoseSlick
    {
        private const string Prefab = "effects/damage/emitters/OilSlick_Medium";
        private static Effect _effect;
        private static bool _looked;

        public static void Spawn(Vector3 world)
        {
            if (Settings.HoseSlickScale <= 0f) return;
            try
            {
                if (!_looked) { _looked = true; Make(); }
                if (_effect == null) return;
                world.y = 0f;                                   // on the sea
                GameObject g = Singleton<EffectsManager>.Instance.spawnEffect(new EffectParameters(_effect, world));
                if (g == null) return;
                if (!g.activeSelf) g.SetActive(true);
                foreach (ParticleSystem ps in g.GetComponentsInChildren<ParticleSystem>(true)) ps.Play();
                ParticleAutoDestroy ad = g.GetComponent<ParticleAutoDestroy>();
                if (ad != null) ad.setTimer(Settings.HoseSlickSeconds);
            }
            catch (Exception ex) { TransferVisualsDriver.Error("hose oil slick", ex); }
        }

        private static void Make()
        {
            GameObject src = Singleton<ResourceLoader>.Instance.getGameObjectResource(Prefab, true);
            if (src == null) { Log.Warn("hose oil slick: no " + Prefab); return; }
            GameObject tmpl = Object.Instantiate(src);
            tmpl.name = "HL hose oil slick";
            tmpl.SetActive(false);
            Object.DontDestroyOnLoad(tmpl);
            float k = Settings.HoseSlickScale;
            foreach (ParticleSystem ps in tmpl.GetComponentsInChildren<ParticleSystem>(true))
            {
                ParticleSystem.MainModule m = ps.main;
                if (m.startSize3D) { m.startSizeXMultiplier *= k; m.startSizeYMultiplier *= k; m.startSizeZMultiplier *= k; }
                else m.startSizeMultiplier *= k;
                ParticleSystem.ShapeModule sh = ps.shape;
                if (sh.enabled) { sh.radius *= k; sh.scale *= k; }
            }
            _effect = (Effect)FormatterServices.GetUninitializedObject(typeof(Effect));
            _effect._name = "HL hose oil slick";
            _effect._singleEffect = tmpl;
            _effect._isAvailable = true;
            _effect._position = Vector3.zero;
            _effect._localRotation = Vector3.zero;
            _effect._scale = Vector3.zero;
        }
    }
}
