#nullable disable warnings
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Vectorier.Gameplay.Animation;
using Vectorier.Gameplay.Camera;
using Vectorier.Gameplay.Controllers;
using Vectorier.Gameplay.Level;
using Vectorier.Gameplay.Models;
using Vectorier.Gameplay.Runners;

namespace Vectorier.Gameplay;

public class LevelMainController
{
    public static class Layer
    {
        public const float Base = -1f;

        public const float Player = -15f;
    }

    protected Location _Location;

    protected LocationCamera _Camera;
    private bool _pauseRender;

    private bool _tutorialPause;

    private uint _frameCount;

    public static LevelMainController current { get; private set; }

    public Location Location => _Location;

    public LocationCamera Camera => _Camera;

    private ModelHuman UserModel
    {
        get
        {
            foreach (var model in _Location.Models)
            {
                if (model.IsBot)
                {
                    continue;
                }
                return model;
            }
            return null;
        }
    }

    private const float HelpDuration = 0.25f;
    private float _helpTime;
    private float _helpStartSpeed;

    public bool ManualSlowMode { get; private set; }
    internal bool TutorialPaused => _tutorialPause;
    internal float Speed => _tutorialPause ? 0f : TutorialAreaRunner.current != null
        ? _helpStartSpeed * Math.Max(0f, 1f - _helpTime / HelpDuration)
        : ManualSlowMode ? 0.1f : 1f;

    public void ToggleSlowMode() => ManualSlowMode = !ManualSlowMode;

    internal float AdvanceClock(float seconds)
    {
        if (_tutorialPause)
            return 0f;
        if (TutorialAreaRunner.current == null)
            return seconds * Speed;

        // Integrate the ramp so a low frame rate doesn't shorten the approach to the stop.
        float start = Speed;
        float elapsed = Math.Min(seconds, HelpDuration - _helpTime);
        _helpTime = Math.Min(HelpDuration, _helpTime + elapsed);
        return (start + Speed) * 0.5f * elapsed;
    }

    public static bool IsHunterMode { get; private set; }

    public bool CanPauseOrReload { get; private set; }

    public bool IsDeath { get; private set; }

    public bool IsWin { get; private set; }

    public static void Init(string level, bool hunterMode = false, bool prediction = false)
    {
        IsHunterMode = hunterMode;
        current = new LevelMainController();
        current.InitLevel(level, prediction);
    }

    public void InitLevel(string level, bool prediction = false)
    {
        _Location = CreateLocation(level);
        AddModeles();
        InitCoins();
        CreateCamera();
        if (!prediction) SoundsManager.PlayMusic(_Location.Music);
        _Location.Start();
        CanPauseOrReload = true;
        if (!prediction) GC.Collect();
    }

    private Location CreateLocation(string level)
    {
        var xmlPath = Path.Combine(VectorPaths.XmlLevels, level);
        return new Location(xmlPath);
    }

    private void AddModeles()
    {
        foreach (var data in _Location.UserData)
        {
            _Location.CreateModelHuman(data);
        }
    }

    private void InitCoins()
    {

    }

    private void CreateCamera()
    {
        _Camera = new LocationCamera();
        _Camera.Init();
        _Camera.Zooming(LocationCamera.CurrentZoom, true);
    }

    public void Render()
    {
        if (!_pauseRender && !_tutorialPause)
        {
            _Camera.UpdatePosition();
            _Location.Render();
            _frameCount++;
        }
    }

    public void HandleNewInput(KeyVariables key)
    {
        if (!_fadingOut && FadeAlpha == 0f)
            UserModel?.ControllerKeys.SetKeyVariable(key);
    }

    public void TutorialAreaActivate(TutorialAreaRunner area)
    {
        _helpTime = 0;
        _helpStartSpeed = ManualSlowMode ? 0.1f : 1f;
        GameplayUI.ShowTutorial(area.Key, area.Description);
    }

    public void TutorialLockGame()
    {
        _tutorialPause = true;
    }

    public void TutorialUnLockGame()
    {
        _tutorialPause = false;
        TutorialAreaRunner.Clear();
        GameplayUI.HideTutorial();
    }

    public void Win(ModelHuman modelHuman, float time)
    {
        if (IsWin || IsDeath || modelHuman == null)
        {
            return;
        }
        modelHuman.IsGadget = false;
        IsWin = true;
        CanPauseOrReload = false;
        _reloadDelay = Math.Max(0f, time);
    }

    public void Murder(ModelHuman modelHuman)
    {
        if (BeginLoss(modelHuman, 0.5f + DeathExtraDelay))
            modelHuman.Death(GameEndType.GE_MURDER);
    }

    public void Death(ModelHuman modelHuman, float time)
    {
        if (modelHuman is { IsBot: false } && BeginLoss(modelHuman, time + DeathExtraDelay))
        {
            modelHuman.Death(GameEndType.GE_DEATH);
            modelHuman.StartPhysics();
        }
    }

    public void Loss(ModelHuman modelHuman, float time)
    {
        if (BeginLoss(modelHuman, time))
        {
            LocationCamera.Current.Stop();
            modelHuman.Death(GameEndType.GE_LOSS);
        }
    }

    public void Arrest(ModelHuman modelHuman) => BeginLoss(modelHuman, 1f + DeathExtraDelay);

    private const float DeathExtraDelay = 0.7f;
    private const float FadeDuration = 0.3f;
    private const float BlackHold = 0.1f;
    private float _reloadDelay = -1f;
    private bool _fadingOut;
    private float _fadeTime;

    internal readonly GameplayClock Clock = new();
    internal float FadeAlpha { get; private set; }

    private bool BeginLoss(ModelHuman model, float delay)
    {
        if (IsWin || IsDeath || model == null)
            return false;
        IsDeath = true;
        CanPauseOrReload = false;
        model.IsGadget = false;
        if (!model.IsBot)
            SoundsManager.DuckMusic(true);
        TutorialUnLockGame();
        _reloadDelay = Math.Max(0f, delay);
        return true;
    }

    // Restart while the screen is black. A manual restart cancels both the timer and the fade.
    internal void UpdateRestart(float seconds, bool paused)
    {
        if (_fadingOut)
        {
            _fadeTime += seconds;
            float remaining = Math.Max(0f, 1f - _fadeTime / FadeDuration);
            FadeAlpha = 1f - remaining * remaining;
            if (_fadeTime >= FadeDuration + BlackHold)
            {
                Reload();
                FadeAlpha = 1f;
                _fadeTime = 0;
            }
            return;
        }
        if (FadeAlpha > 0f)
        {
            _fadeTime += seconds;
            float remaining = Math.Max(0f, 1f - _fadeTime / FadeDuration);
            FadeAlpha = remaining * remaining;
        }
        if (paused || _reloadDelay < 0f)
            return;

        _reloadDelay -= seconds;
        if (_reloadDelay > 0f)
            return;
        _reloadDelay = -1f;
        if (IsWin)
        {
            Reload();
            return;
        }
        _fadeTime = 0;
        _fadingOut = true;
    }

    public void ReloadButton()
    {
        Reload();
    }

    /// <summary>
    /// Reload Moves (debug panel, no key): moves.xml and the animation .bin files are read again, then the level
    /// restarts with them. For modders changing moves without restarting the game.
    /// </summary>
    public void ReloadMovesButton()
    {
        Console.WriteLine("Reload moves");
        if (!AnimationLoader.Current.ReloadMoves(out string? error))
        {
            Console.WriteLine("moves.xml could not be reloaded: " + error);
            VectorGame.ShowNotice("moves.xml could not be reloaded (the previous moves are kept): " + error, true);
            return;
        }
        // Trick areas load their trick's frames when the level is built: again for the new moves.
        foreach (var area in _Location.Sets.AllRunners.OfType<AreaRunner>())
            area.LoadBinaryIfTrick();
        Reload();
        VectorGame.ShowNotice($"Moves reloaded ({Animations.Animation.Count} moves)", false);
    }

    protected void Reload()
    {
        Console.WriteLine("Reload");
        _reloadDelay = -1f;
        _fadingOut = false;
        FadeAlpha = 0;
        SoundsManager.DuckMusic(false);
        Clock.Reset();
        GameplayUI.Reset();
        _Location.Reload();
        foreach (var model in _Location.Models)
        {
            model.ControllerAnimations?.ClearTrace(); // Moves Information: nothing played yet
        }
        TutorialUnLockGame();
        InitCoins();
        _Camera.Reset();
        _Camera.Zooming(LocationCamera.CurrentZoom, true);
        _Location.Start();
        _Camera.UpdatePosition();
        _pauseRender = false;
        IsWin = false;
        ManualSlowMode = false;
        CanPauseOrReload = true;
        IsDeath = false;
        _frameCount = 0;
    }

    public List<ModelHuman> GetModelsByNames(List<string> modelHumanNames)
    {
        var list = new List<ModelHuman>();
        foreach (var modelName in modelHumanNames)
        {
            var model = GetModelByName(modelName);
            if (model != null)
                list.Add(model);
        }
        return list;
    }

    public ModelHuman GetModelByName(string name)
    {
        return _Location.GetModelByName(name);
    }

    public static void Clear()
    {
        current = null;
    }
}
