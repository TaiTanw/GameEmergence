using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

/// <summary>
/// 场景切换管理器
/// </summary>
public partial class SceneChangeMgr : BaseMgr<SceneChangeMgr>, IPlayerRunRefreshRules, IPlayerTutorialRefreshRules
{
    const string MenuSceneName = "BeginScenes";
    Player body;
    Player spirit;
    PlayerLifecycleRules levelRules;
    readonly PlayerEffectLedger effects = new PlayerEffectLedger();
    string StandaloneScenePath => Main.Instance != null ? Main.Instance.StandaloneScenePath : null;
    bool refreshing;
    public bool IsFailureRecovering => refreshing;
    bool loading;
    public bool IsLoading => loading;
    int loadSerial;
    bool enterFromMenu;
    public bool GameMenuOpen { get; private set; }
    float timeScaleBeforeMenu;
    string gameplayMessage;
    float messageUntil;
    public string GameplayMessage => Time.unscaledTime < messageUntil ? gameplayMessage : null;
    public string MenuMessage { get; private set; }

    void ShowGameplayMessage(string message)
    {
        gameplayMessage = message;
        messageUntil = Time.unscaledTime + 4f;
        if (SceneManager.GetActiveScene().name == MenuSceneName) MenuMessage = message;
    }

    /// <summary>人工阅读：固定 ESC → 本关菜单 → 原世界暂停入口；关闭后按当前模式恢复，不重置现场。</summary>
    public bool ToggleGameMenu()
    {
        if (GameMenuOpen)
        {
            // 指南先返回菜单首页，保留原时间、世界许可和输入暂停。
            var menu = UIMgr.Instance.GetUILayer(E_UILayer.Top).GetComponentInChildren<GameMenuPanel>();
            if (menu != null && menu.ReturnFromGuide()) return true;
            CloseGameMenu();
            return true;
        }
        if (IsEnding && !loading)
        {
            GameMenuOpen = true; timeScaleBeforeMenu = Time.timeScale;
            InputControlMgr.Instance.SetMenuInputPaused(true);
            Time.timeScale = 0f; endingHost.SetPaused(true);
            UIMgr.Instance.ShowOneUI<GameMenuPanel>(E_UILayer.Top);
            return true;
        }
        // 安全：菜单和关卡加载期间没有可暂停的游戏，不显示关内菜单。
        if (loading || refreshing || body == null || SceneLevelSetup.Current == null
            || (InputControlMgr.Instance.Player == null && !EscapeSelectionPending && !escapeHandoff))
            return false;
        GameMenuOpen = true;
        timeScaleBeforeMenu = Time.timeScale;
        InputControlMgr.Instance.SetMenuInputPaused(true);
        Time.timeScale = 0f;
        PlayerLifecycleRules.SetWorldPaused(true);
        UIMgr.Instance.ShowOneUI<GameMenuPanel>(E_UILayer.Top);
        return true;
    }

    void CloseGameMenu()
    {
        // 安全：未打开时不恢复一个并未由菜单保存的时间与输入状态。
        if (!GameMenuOpen) return;
        GameMenuOpen = false;
        UIMgr.Instance.HideOneUI<GameMenuPanel>();
        Time.timeScale = loading || refreshing ? 0f : timeScaleBeforeMenu;
        // 实际逻辑：漫游继续暂停世界；教学和模拟恢复，平台不会追赶菜单停留时间。
        PlayerLifecycleRules.SetWorldPaused(loading || refreshing || (levelRules != null &&
            ((levelRules.Stage == PlayerGameplayStage.Exploration && !levelRules.IsSimulation)
                || levelRules.EscapeSelectionPending)));
        InputControlMgr.Instance.SetMenuInputPaused(false);
        if (IsEnding) endingHost.SetPaused(false);
    }

    /// <summary>场景模式请求与区域规则调用同一入口；当前控制对象不变，失败留在原模式。</summary>
    public bool SetSimulation(bool simulation, PlayerFormChangeReason reason = PlayerFormChangeReason.Manual)
    {
        if (loading || refreshing || levelRules == null || spirit == null) return false;
        return spirit.RequestSpiritForm(!simulation, reason);
    }

    public bool CanResetTrial => !loading && !refreshing && !GameMenuOpen && Time.timeScale > 0f
        && levelRules != null && levelRules.Stage == PlayerGameplayStage.Exploration
        && levelRules.IsSimulation && !levelRules.EscapeSelectionPending
        && spirit != null && InputControlMgr.Instance.Player == spirit;

    public bool CanStartEscape => !loading && !refreshing && !GameMenuOpen && Time.timeScale > 0f
        && levelRules != null && levelRules.Stage == PlayerGameplayStage.Exploration
        && !levelRules.EscapeSelectionPending && body != null && spirit != null;
    public bool EscapeSelectionPending => levelRules != null && levelRules.EscapeSelectionPending && !escapeHandoff;

    /// <summary>主动和耗尽共用三项降费购买；下一页锁存体能结果，再沿原消散交接。</summary>
    public bool StartEscape()
    {
        SceneLevelSetup setup = SceneLevelSetup.Current;
        if (!CanStartEscape || setup == null || !EnsureUpgradeCatalog() || !ValidEscapeSetup(setup)) return false;
        if (!ValidateAutomaticPool(setup)) return false;
        // 配置错误在购买／暂停前指出；不以占位延时跳过消散。
        if (!ValidateEscapeHandoff(setup)) return false;
        if (!levelRules.BeginEscapeSelection()) return false;
        InputControlMgr.Instance.BindPlayer(null);
        ResetEscapePreparation();
        ListEscapeCostOffers();
        return true;
    }

    public bool PurchaseEscapeAbility(int index)
    {
        // 本次三项固定，重复购买只提升该项等级，不交接或重新抽取。
        if (!CanPrepareEscape || effects.AutomaticResultLocked || preparationConfirmed || index < 0 || index >= escapeOffers.Count)
            return false;
        PlayerUpgradeDefinition item = escapeOffers[index];
        if (!effects.CanUpgrade(item.Kind)) return false;
        if (!ValidateActorUpgradeValues(body, out string error)
            || !ValidateActorUpgradeValues(spirit, out error))
        {
            ShowGameplayMessage(error);
            return false;
        }
        return effects.TryUpgrade(escapeOffers[index].Kind, levelRules.Cognition);
    }

    static bool ValidEscapeSetup(SceneLevelSetup setup)
    {
        if (setup.ValidateEscapePreparation(out string error)) return true;
        Debug.LogError(error, setup);
        return false;
    }

    /// <summary>受理一次异步失败演出，返回 false 保持死亡待处理；全黑后才重建同关探索。</summary>
    public bool TryRestartExploration(Player deadPlayer)
    {
        SceneLevelSetup setup = SceneLevelSetup.Current;
        if (loading || refreshing || setup == null || setup.Teaching || deadPlayer != body
            || deadPlayer == null || !deadPlayer.PendingDeath.HasValue
            || levelRules == null || levelRules.Stage != PlayerGameplayStage.Escape || !CanSpawnSpirit(setup)) return false;
        refreshing = true;
        int serial = ++loadSerial;
        PlayerDeathRequest request = deadPlayer.PendingDeath.Value;
        PlayerLifecycleRules previousRules = levelRules;
        InputControlMgr.Instance.InputOpenOrClose(false);
        InputControlMgr.Instance.BindPlayer(null);
        PlayerLifecycleRules.SetWorldPaused(true);
        Time.timeScale = 0f;
        UIMgr.Instance.ShowOneUI<FailureRecoveryPanel>(E_UILayer.Top, panel =>
        {
            // 退出／换关已经作废本轮时，迟到的面板回调不能再重置场景。
            if (serial != loadSerial) return;
            string error = null;
            if (panel == null || !panel.ValidateSettings(out error))
            {
                Debug.LogError(panel == null ? "逃生失败面板缺失。" : error);
                ReturnToMenu();
                return;
            }
            MonoPublicMgr.Instance.StartCoroutine(RecoverEscape(panel, setup, previousRules, request, serial));
        });
        return false;
    }

    IEnumerator RecoverEscape(FailureRecoveryPanel panel, SceneLevelSetup setup,
        PlayerLifecycleRules previousRules, PlayerDeathRequest request, int serial)
    {
        yield return FadeFailure(panel, 0f, 1f, serial);
        if (serial != loadSerial) yield break;
        // 留一帧真正的全黑，之后才提交世界／认知／角色的重置。
        yield return null;
        if (serial != loadSerial) yield break;
        bool restored = false;
        try
        {
            restored = RestoreExplorationAfterFailure(setup);
        }
        catch (System.Exception error) { Debug.LogException(error); }
        if (!restored)
        {
            Debug.LogError("逃生失败复位未完成，返回菜单。", setup);
            ReturnToMenu();
            yield break;
        }
        previousRules.CompleteEscapeRecovery(request);
        InputControlMgr.Instance.SnapCameraToPlayer();
        yield return FadeFailure(panel, 1f, 0f, serial);
        if (serial != loadSerial) yield break;
        UIMgr.Instance.HideOneUI<FailureRecoveryPanel>();
        refreshing = false;
        Time.timeScale = GameMenuOpen ? 0f : 1f;
        InputControlMgr.Instance.InputOpenOrClose(true);
    }

    IEnumerator FadeFailure(FailureRecoveryPanel panel, float from, float to, int serial)
    {
        float duration = to > from ? panel.DarkenSeconds : panel.BrightenSeconds;
        float elapsed = 0f;
        panel.SetWeight(from);
        while (elapsed < duration)
        {
            if (serial != loadSerial) yield break;
            elapsed += Time.unscaledDeltaTime;
            panel.SetWeight(Mathf.Lerp(from, to, Mathf.Clamp01(elapsed / duration)));
            yield return null;
        }
        if (serial == loadSerial) panel.SetWeight(to);
    }

    bool RestoreExplorationAfterFailure(SceneLevelSetup setup)
    {
        InputControlMgr.Instance.BindPlayer(null);
        body.PrepareRuntimeRefresh();
        body.ApplyCapabilities(PlayerCapabilityPermissions.Standby);
        PlayerLifecycleRules.SetWorldPaused(true);
        setup.RisingWater?.RestoreRunDefaults();
        foreach (GameObject root in setup.gameObject.scene.GetRootGameObjects())
            foreach (BasicPhysicalObject source in root.GetComponentsInChildren<BasicPhysicalObject>(true))
                source.RestoreEnvironmentDefaults();
        PlayerLifecycleRules.RestoreWorldDefaults(setup.gameObject.scene);
        foreach (GameObject root in setup.gameObject.scene.GetRootGameObjects())
            foreach (SceneProp prop in root.GetComponentsInChildren<SceneProp>(true)) prop.RestoreDefault();
        levelRules.MapRecord?.Reset();
        effects.ResetCurrentLevel();
        DataAndInitMgr.Instance.DiscardCurrentLevelEndingVector();
        ResetEscapePreparation();
        body.RefreshRuntime(setup.BodyPoint, true);
        PlaceDepth(body, setup.BodyPose);
        ReleaseLevelRules();
        return SpawnSpirit(setup);
    }

    public bool TryRestartTeaching(Player deadPlayer)
    {
        if (loading || refreshing || deadPlayer != body || SceneLevelSetup.Current == null || !SceneLevelSetup.Current.Teaching)
            return false;
        effects.ResetCurrentLevel();
        DataAndInitMgr.Instance.DiscardCurrentLevelEndingVector();
        if (StandaloneScenePath != null) LoadLevel(-1, StandaloneScenePath);
        else EnterLevel(LevelStageMgr.Instance.LevelIndex, DataAndInitMgr.Instance.LoadLevelOrder());
        // 异步重开尚未安置完成时不报告死亡已处理；新关组装会显式恢复死亡周期。
        return false;
    }

    public bool CanEditEnvironment => !loading && !refreshing && !GameMenuOpen && Time.timeScale > 0f
        && levelRules != null && levelRules.CanEditEnvironment && InputControlMgr.Instance.Player == spirit;

    public CognitionBackpack CurrentCognitionBackpack => levelRules?.CognitionBackpack;

    public EnvironmentEditDraft BeginEnvironmentEdit(BasicPhysicalObject source) =>
        CanEditEnvironment ? levelRules.BeginEnvironmentEdit(source) : null;

    public void CancelEnvironmentEdit() => levelRules?.CancelEnvironmentEdit();

    public bool ConfirmEnvironmentEdit(EnvironmentEditDraft draft, out string error)
    {
        error = null;
        if (!CanEditEnvironment) { error = "当前不能确认环境修改。"; return false; }
        return levelRules.ConfirmEnvironmentEdit(draft, out error);
    }

    public int GetPushableEnvironmentOverlapCount(BasicPhysicalObject source) =>
        CanEditEnvironment && source != null ? LevelBoxContext.CountPushableOverlaps(source) : 0;

    public bool EditEnvironmentParameter(BasicPhysicalObject source, int index, float value)
    {
        if (!CanEditEnvironment) return false;
        return levelRules.TryEditEnvironmentParameter(source, index, value);
    }

    /// <summary>界面试验重置入口；地图前使用固定起点，后续地图目标仍交给同一规则安置。</summary>
    public bool ResetTrial()
    {
        // 安全：加载、菜单暂停或控制交接时不消费重置请求。
        if (!CanResetTrial || SceneLevelSetup.Current == null) return false;
        Vector2 point = SceneLevelSetup.Current.TrialPoint;
        // 地图启用后只校验实际格子目标；未启用时才校验试验起点。
        if (!levelRules.TryGetTrialResetPoint(point, out point, out string error))
        {
            Debug.LogWarning(error);
            ShowGameplayMessage(error);
            return false;
        }
        gameplayMessage = null;
        InputControlMgr input = InputControlMgr.Instance;
        bool enabled = input.InputEnabled;
        if (enabled) input.InputOpenOrClose(false);
        try { return levelRules.TryResetTrial(point); }
        finally { if (enabled) input.InputOpenOrClose(true); }
    }

    void ReleaseLevelRules()
    {
        CancelEscapeHandoff();
        levelRules?.Release();
        // 生命周期：卸关或返回菜单时移除本关计时，下一关只登记一次。
        if (levelRules != null && !MonoPublicMgr.IsQuitting)
            MonoPublicMgr.Instance.RemoveUpdatEvent(AdvanceLevelCognition);
        LevelStageMgr.Instance.BindRules(null);
        levelRules = null;
        gameplayMessage = null;
        PlayerLifecycleRules.SetWorldPaused(false);
    }

    void AdvanceLevelCognition()
    {
        // 暂停约束：加载与关内菜单不产生模拟费用；其余情况用随 TimeScale 推进的游戏时间。
        if (loading || GameMenuOpen || levelRules == null || Time.timeScale <= 0f) return;
        levelRules.AdvanceSimulationTime(Time.deltaTime);
        levelRules.AdvanceExplorationMap();
        if (levelRules.CognitionExhaustionRequested && !levelRules.EscapeSelectionPending)
        {
            // 耗尽优先结束探索；未确认的预览取消，已确认配置和背包仍保留。
            levelRules.CancelEnvironmentEdit();
            StartEscape();
        }
    }

    /// <summary>按已保存的关序号进入。没有存档时是第一关。</summary>
    public void EnterSavedLevel()
    {
        if (loading || StandaloneScenePath != null) return;
        MenuMessage = null;
        if (!EnsureUpgradeCatalog()) return;
        LevelOrderFile order = DataAndInitMgr.Instance.LoadLevelOrder();
        if (!DataAndInitMgr.Instance.LoadPlayerProgress(effects, out int index))
        { ShowGameplayMessage("进度读取失败，请检查存档。已保留原存档。"); return; }
        if (!string.IsNullOrEmpty(DataAndInitMgr.Instance.SavedEndingScene))
        { EnterEnding(DataAndInitMgr.Instance.SavedEndingScene, index, true); return; }
        // 安全：进度超出当前顺序时回到第一关。
        if (order.scenes == null || index < 0 || index >= order.scenes.Length) index = 0;
        EnterLevel(index, order);
    }

    /// <summary>进入顺序中的下一关。最后一关不再往后。</summary>
    public void EnterNextLevel()
    {
        if (StandaloneScenePath != null) return;
        LevelOrderFile order = DataAndInitMgr.Instance.LoadLevelOrder();
        EnterLevel(DataAndInitMgr.Instance.LoadLevelIndex() + 1, order, true);
    }

    /// <summary>直接安置已打开的关卡。关序号 -1 表示本次运行没有正式关序。</summary>
    internal bool EnterStandaloneLevel()
    {
        if (loading || !EnsureUpgradeCatalog()) return false;

        effects.ResetAll();
        DataAndInitMgr.Instance.DiscardCurrentLevelEndingVector();
        loading = true;
        enterFromMenu = true;
        Time.timeScale = 0f;
        int serial = ++loadSerial;
        PlaceBody(-1, serial, placed => FinishEnter(-1, serial, placed, false));
        return true;
    }

    /// <summary>还在关卡里就结束本局并载回开始场景。人已经在菜单时返回 false，让界面自己退一层。</summary>
    public bool ReturnToMenu()
    {
        if (Main.Instance != null) Main.Instance.StandaloneScenePath = null;
        CancelLevelClear();
        CloseGameMenu();
        ReleaseEnding();
        UIMgr.Instance.HideOneUI<GameplayPanel>();
        int serial = ++loadSerial;
        loading = false;
        refreshing = false;
        CancelEscapeHandoff();
        UIMgr.Instance.HideOneUI<FailureRecoveryPanel>();
        InputControlMgr.Instance.EndTransitionView(true);
        body?.GetComponentInChildren<PresentationLayer>()?.SetTransitionPlayback(false);
        Time.timeScale = 1f;
        ReleaseLevelRules();
        effects.ResetCurrentLevel();
        DataAndInitMgr.Instance.DiscardCurrentLevelEndingVector();
        ResetEscapePreparation();
        InputControlMgr.Instance.BindPlayer(null);
        InputControlMgr.Instance.InputOpenOrClose(false);
        // 实际逻辑：不在开始场景就结束本局。实体跨场景，必须显式销毁。
        bool inLevel = SceneManager.GetActiveScene().name != MenuSceneName;
        DestroyActor(ref spirit);
        DestroyActor(ref body);
        if (!inLevel)
        {
            InputControlMgr.Instance.SilenceGameListener();
            UIMgr.Instance.HideOneUI<LoadingPanel>();
            return false;
        }
        UIMgr.Instance.HideOneUI<ChangePanel>();
        loading = true;
        UIMgr.Instance.ShowOneUI<LoadingPanel>(E_UILayer.Top, panel =>
        {
            if (serial != loadSerial || panel == null) return;
            panel.SetPixelationEnabled(false);
            panel.SetTransitionWeight(1f);
        });
        LoadSceneAsync(MenuSceneName, () =>
        {
            // 实际逻辑：加载被新的进入或返回作废时，不能关掉新的加载页。
            if (serial != loadSerial) return;
            InputControlMgr.Instance.SilenceGameListener();
            UIMgr.Instance.ShowOneUI<BeginPanel>(callBack: begin =>
                MonoPublicMgr.Instance.StartCoroutine(RevealMenu(begin, serial)));
        });
        return true;
    }

    IEnumerator RevealMenu(BeginPanel begin, int serial)
    {
        // 菜单资源及视频首帧就绪后才揭开黑幕，不在场景加载回调里提前露出底色。
        while (!begin.IsFullyShown)
        { if (serial != loadSerial) yield break; yield return null; }
        if (serial != loadSerial) yield break;
        LoadingPanel mask = null;
        UIMgr.Instance.GetOnePanel<LoadingPanel>(panel => mask = panel);
        yield return FadeTransition(mask, 1f, 0f, serial);
        if (serial != loadSerial) yield break;
        loading = false;
        UIMgr.Instance.HideOneUI<LoadingPanel>();
        begin.GetComponent<CanvasGroup>().interactable = true;
    }

    void EnterLevel(int index, LevelOrderFile order, bool confirmPrevious = false, bool keepLevelClearPlayback = false)
    {
        // 安全：没有顺序时不编造关卡。
        if (order.scenes == null || order.scenes.Length == 0)
        {
            Debug.LogError("关卡顺序还没生成，不能进入场景。");
            return;
        }
        if (index < 0 || index >= order.scenes.Length)
        {
            Debug.Log("已经是顺序中的最后一关。");
            return;
        }
        LoadLevel(index, order.scenes[index], confirmPrevious, keepLevelClearPlayback);
    }

    void LoadLevel(int index, string sceneName, bool confirmPrevious = false, bool keepLevelClearPlayback = false)
    {
        if (loading)
        {
            Debug.Log("场景正在加载。");
            return;
        }
        // 安全：核对场景后再关闭输入。
        if (string.IsNullOrWhiteSpace(sceneName) || !Application.CanStreamedLevelBeLoaded(sceneName))
        {
            Debug.LogError($"关卡不能加载：{sceneName}，请核对构建设置。");
            return;
        }
        // 通关完成才能把同次循环带入加载；其它换关主动作废旧等待。
        if (keepLevelClearPlayback) clearingLevel = false;
        else CancelLevelClear();
        ReleaseEnding();
        refreshing = false;
        CancelEscapeHandoff();
        UIMgr.Instance.HideOneUI<FailureRecoveryPanel>();
        loading = true;
        // 换关被受理时立即作废旧死亡，不能等淡出结束后再阻止迟到扣费。
        levelRules?.Release();
        CloseGameMenu();
        UIMgr.Instance.HideOneUI<GameplayPanel>();
        int serial = ++loadSerial;
        enterFromMenu = SceneManager.GetActiveScene().name == MenuSceneName;
        // 实际逻辑：从渐暗开始暂停世界；镜头和实体动画独立使用真实时间。
        Time.timeScale = 0f;
        // 实际逻辑：主菜单只做黑屏淡入淡出。关与关之间才把镜头缓动到实体。
        InputControlMgr.Instance.InputOpenOrClose(false);
        if (!enterFromMenu && body != null)
        {
            body.GetComponentInChildren<PresentationLayer>()?.SetTransitionPlayback(true);
            spirit?.GetComponentInChildren<PresentationLayer>()?.SetTransitionHidden(true);
            InputControlMgr.Instance.BeginTransitionView(body.transform, false);
        }
        UIMgr.Instance.ShowOneUI<LoadingPanel>(E_UILayer.Top, panel =>
        {
            if (serial != loadSerial || panel == null) return;
            panel.SetPixelationEnabled(!enterFromMenu);
            MonoPublicMgr.Instance.StartCoroutine(DarkenThenLoad(panel, index, sceneName, confirmPrevious, serial));
        });
    }

    IEnumerator DarkenThenLoad(LoadingPanel panel, int index, string sceneName, bool confirmPrevious, int serial)
    {
        yield return FadeTransition(panel, 0f, 1f, serial);
        if (serial != loadSerial) yield break;
        // 跨关先让加载角色真正居中，才卸载背景；帧率与原镜头距离不决定安置时机。
        while (!enterFromMenu && body != null && InputControlMgr.Instance.HasTransitionCamera
            && !InputControlMgr.Instance.TransitionViewComplete)
        {
            if (serial != loadSerial) yield break;
            yield return null;
        }
        if (serial != loadSerial) yield break;
        // 开始封面只在全黑后退出；首次遮罩加载等待期间始终保留原画面。
        if (enterFromMenu) UIMgr.Instance.HideOneUI<BeginPanel>();
        ReleaseLevelRules();
        InputControlMgr.Instance.BindPlayer(null);
        if (body != null) body.ApplyCapabilities(PlayerCapabilityPermissions.Standby);
        if (spirit != null) spirit.ApplyCapabilities(PlayerCapabilityPermissions.Standby);
        DestroyActor(ref spirit);
        // 实际逻辑：全暗后才卸载旧关，新关物体在安置前保持暂停。
        LoadSceneAsync(sceneName, () =>
        {
            if (serial != loadSerial) return;
            PlaceBody(index, serial, placed => FinishEnter(index, serial, placed, confirmPrevious));
        });
    }

    IEnumerator FadeTransition(LoadingPanel panel, float from, float to, int serial)
    {
        float duration = panel != null ? (to > from ? panel.FadeOutDuration : panel.FadeInDuration) : .7f;
        float elapsed = 0f;
        panel?.SetTransitionWeight(from);
        while (elapsed < duration)
        {
            // 实际逻辑：作废的协程只退出，清理由取消入口处理，不能关掉新一轮镜头。
            if (serial != loadSerial) yield break;
            elapsed += Mathf.Min(Time.unscaledDeltaTime, .05f);
            panel?.SetTransitionWeight(Mathf.Lerp(from, to, Mathf.Clamp01(elapsed / duration)));
            yield return null;
        }
        if (serial == loadSerial) panel?.SetTransitionWeight(to);
    }

    void FinishEnter(int index, int serial, bool placed, bool confirmPrevious)
    {
        // 实际逻辑：返回或新的进入已经作废这一轮时，不再写进度、也不再打开输入。
        if (serial != loadSerial)
        {
            // 安全：这次加载已被返回菜单作废时恢复时间；新的一次进入仍由它自己暂停。
            if (!loading) Time.timeScale = 1f;
            return;
        }
        if (!placed)
        {
            // 安全：新关已经换上，安置失败不能停在没有操作的场景里。上一关进度和效果确认都未写入。
            Time.timeScale = 1f;
            loading = false;
            InputControlMgr.Instance.EndTransitionView();
            Debug.Log("关卡安置失败，返回菜单。");
            ReturnToMenu();
            return;
        }
        // 菜单进关仍全黑缓冲；普通跨关保持实体加载动画可见，前景镜头持续锁住中心。
        body?.GetComponentInChildren<PresentationLayer>()?.SetTransitionHidden(enterFromMenu);
        if (!enterFromMenu && body != null)
        {
            spirit?.GetComponentInChildren<PresentationLayer>()?.SetTransitionHidden(true);
            InputControlMgr.Instance.BeginTransitionView(body.transform, true);
        }
        else InputControlMgr.Instance.SnapCameraToPlayer();
        // 只有正式进关才确认永久效果和关序。
        if (StandaloneScenePath == null && !SaveEnteredLevel(index, confirmPrevious))
        {
            Debug.LogError("关序及永久升级保存失败，返回菜单并保留此前进度。");
            ReturnToMenu();
            return;
        }
        // 实际逻辑：角色和规则安置成功就恢复物理，输入仍关闭；探索的世界许可继续由阶段规则决定。
        Time.timeScale = 1f;
        UIMgr.Instance.ShowOneUI<LoadingPanel>(E_UILayer.Top, panel =>
        {
            if (serial != loadSerial) return;
            MonoPublicMgr.Instance.StartCoroutine(BrightenThenPlay(panel, serial));
        });
    }

    bool SaveEnteredLevel(int index, bool confirmPrevious)
    {
        int[] previousLevels = effects.CaptureConfirmedUpgradeLevels();
        PlayerEffectRecord[] previousEffects = effects.CaptureConfirmedEffects();
        if (confirmPrevious) effects.CommitLevel();
        if (DataAndInitMgr.Instance.SavePlayerProgress(index, effects)) return true;

        // 写盘失败时撤销本次确认。
        effects.RestoreConfirmed(previousLevels, previousEffects);
        return false;
    }

    IEnumerator BrightenThenPlay(LoadingPanel panel, int serial)
    {
        bool uiReady = false;
        // 游戏面板也可能首次异步加载，放在黑幕下完成，避免揭幕后才突然出现。
        UIMgr.Instance.ShowOneUI<GameplayPanel>(E_UILayer.Bottom, _ => uiReady = true);
        while (!uiReady)
        { if (serial != loadSerial) yield break; yield return null; }
        yield return null;
        if (serial != loadSerial) yield break;
        float settleDuration = panel != null ? panel.PhysicsSettleDuration : .25f;
        float elapsed = 0f;
        // 实际逻辑：用有限的全黑时间容纳出生点小幅下落，不额外模拟物理，也不无限等待落地。
        panel?.SetTransitionWeight(1f);
        while (elapsed < settleDuration)
        {
            if (serial != loadSerial) yield break;
            yield return null;
            elapsed += Time.unscaledDeltaTime;
        }
        if (serial != loadSerial) yield break;
        // 菜单揭幕前对齐实际落点；跨关已持续居中，保持同一前景画面直到背景揭完。
        if (!enterFromMenu && body != null) InputControlMgr.Instance.BeginTransitionView(body.transform, true);
        else InputControlMgr.Instance.SnapCameraToPlayer();
        body?.GetComponentInChildren<PresentationLayer>()?.SetTransitionHidden(false);
        yield return FadeTransition(panel, 1f, 0f, serial);
        if (serial != loadSerial) yield break;
        InputControlMgr.Instance.EndTransitionView();
        CancelLevelClear();
        body?.GetComponentInChildren<PresentationLayer>()?.SetTransitionPlayback(false);
        spirit?.GetComponentInChildren<PresentationLayer>()?.SetTransitionHidden(false);
        loading = false;
        UIMgr.Instance.HideOneUI<LoadingPanel>();
        InputControlMgr.Instance.InputOpenOrClose(true);
    }

    /// <summary>按关卡配置安置本体和精神体，再把输入交给当前控制对象。</summary>
    void PlaceBody(int index, int serial, UnityAction<bool> done)
    {
        SceneLevelSetup setup = SceneLevelSetup.Current;
        // 安全：场景没摆关卡配置时不创建或搬走实体，也不记进度。
        if (setup == null)
        {
            Debug.LogError("当前场景没有关卡配置。");
            done?.Invoke(false);
            return;
        }
        LevelStageMgr.Instance.Note(index, setup.Teaching);
        EnsureBody(serial, ok =>
        {
            if (serial != loadSerial) return;
            // 安全：实体没就绪时不安置，也不把控制权交给精神体。
            if (!ok || body == null)
            {
                done?.Invoke(false);
                return;
            }
            // 制作配置及当前等级先核对；坏基础值不进入绑定、刷新或后续永久确认。
            if (!ValidateActorUpgradeValues(body, out string attributeError))
            {
                Debug.LogError(attributeError, body);
                done?.Invoke(false);
                return;
            }
            // 实际逻辑：先绑输入再刷新，状态机才能在 Start 之前拿到操作数据。
            InputControlMgr.Instance.BindPlayer(body);
            body.BindEffectLedger(effects);
            body.RefreshRuntime(setup.BodyPoint, preserveLevelClear: body.IsLevelClearing);
            PlaceDepth(body, setup.BodyPose);
            if (setup.Teaching)
            {
                levelRules = new PlayerLifecycleRules(body, null, this, new LevelCognition(0f));
                levelRules.ConfigureStage(PlayerGameplayStage.Tutorial);
                LevelStageMgr.Instance.BindRules(levelRules);
                body.BindDeathReceiver(levelRules);
                body.ApplyCapabilities(PlayerCapabilityPermissions.Walking);
                done?.Invoke(true);
                return;
            }
            // 实际逻辑：非教学关实体停在出生点，控制交给初始飞行的本关精神体。
            body.ApplyCapabilities(PlayerCapabilityPermissions.Standby);
            done?.Invoke(SpawnSpirit(setup));
        });
    }

    bool SpawnSpirit(SceneLevelSetup setup)
    {
        if (!CanSpawnSpirit(setup))
        {
            Debug.LogError("精神体预设、出生点或上涨水配置无效，不能开始探索。", setup);
            return false;
        }
        // 预设基础值与当前永久等级须在实例化前兼容，不能让坏预设的 Awake／Start 先执行。
        if (!ValidateActorUpgradeValues(setup.SpiritPrefab.GetComponent<Player>(), out string attributeError))
        {
            Debug.LogError(attributeError, setup.SpiritPrefab);
            return false;
        }
        // 实际逻辑：上一只还在时先去掉，这一关再新建。
        DestroyActor(ref spirit);
        // 安全：没指定预设时不造精神体，实体保持待机。
        if (setup.SpiritPrefab == null)
        {
            Debug.LogError("非教学关没有指定精神体预设。", setup);
            return false;
        }
        GameObject created = Object.Instantiate(setup.SpiritPrefab, setup.SpiritPose, Quaternion.identity);
        spirit = created.GetComponent<Player>();
        // 安全：预设身份不对时不把实体的控制权交出去。
        if (spirit == null || spirit.Identity != PlayerIdentity.Spirit)
        {
            Debug.LogError("精神体预设的身份不是精神体。", created);
            if (created != null) Object.Destroy(created);
            spirit = null;
            return false;
        }
        InputControlMgr.Instance.BindPlayer(spirit);
        spirit.BindEffectLedger(effects);
        spirit.RefreshRuntime(setup.SpiritPoint);
        PlaceDepth(spirit, setup.SpiritPose);
        levelRules = new PlayerLifecycleRules(body, spirit, this,
            cognition: new LevelCognition(setup.InitialCognition), formCost: setup.FormChangeCost,
            simulationCognitionPerSecond: setup.SimulationCognitionPerSecond);
        levelRules.BindEffectLedger(effects);
        if (!levelRules.BindCognitionBackpack(setup))
        {
            DestroyActor(ref spirit);
            ReleaseLevelRules();
            return false;
        }
        if (!levelRules.BeginExploration(setup.ManualFormCooldown))
        {
            Debug.LogError("精神体飞行初始化失败。", spirit);
            DestroyActor(ref spirit);
            ReleaseLevelRules();
            return false;
        }
        LevelStageMgr.Instance.BindRules(levelRules);
        levelRules.BindExplorationMap(setup);
        // 此精神体只在创建时订阅一次；复用原四秒提示框，不改失败的形态／认知／冷却。
        spirit.GetComponent<CharacterPhysics>().WalkingRestoreRejected += _ =>
            ShowGameplayMessage("无法在物体内部转换");
        if (!setup.PrepareRisingWater(out string waterError))
        { Debug.LogError(waterError, setup); return false; }
        MonoPublicMgr.Instance.AddUpdatEvent(AdvanceLevelCognition);
        return true;
    }

    static bool CanSpawnSpirit(SceneLevelSetup setup)
    {
        if (setup == null || setup.SpiritPrefab == null) return false;
        if (!setup.ValidateRisingWaterConfiguration(out string waterError))
        { Debug.LogError(waterError, setup); return false; }
        Player configured = setup.SpiritPrefab.GetComponent<Player>();
        Vector2 spiritPoint = setup.SpiritPoint, bodyPoint = setup.BodyPoint;
        return configured != null && configured.Identity == PlayerIdentity.Spirit
            && Finite(spiritPoint) && Finite(bodyPoint)
            && Finite(setup.SpiritPose.z) && Finite(setup.BodyPose.z);
    }

    static bool Finite(Vector2 point) => !float.IsNaN(point.x) && !float.IsInfinity(point.x)
        && !float.IsNaN(point.y) && !float.IsInfinity(point.y);

    static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    /// <summary>出生标记的深度只写角色根节点，平面坐标仍走原来的刷新。</summary>
    static void PlaceDepth(Player actor, Vector3 pose)
    {
        if (actor == null || !Finite(pose.z)) return;
        Vector3 position = actor.transform.position;
        position.z = pose.z;
        actor.transform.position = position;
    }

    static void DestroyActor(ref Player actor)
    {
        if (actor != null) Object.Destroy(actor.gameObject);
        actor = null;
    }

    void EnsureBody(int serial, UnityAction<bool> ready)
    {
        if (serial != loadSerial) return;
        if (body != null)
        {
            // 安全：已经留下的对象必须是实体，不能把精神体当成跨关角色。
            if (body.Identity != PlayerIdentity.Body)
            {
                Debug.LogError("已有角色的身份不是实体。", body);
                ready?.Invoke(false);
                return;
            }
            ready?.Invoke(true);
            return;
        }
        string model = InputControlMgr.Instance.PlayerModleName;
        // 安全：没有实体预设名时不能凭空造玩家。
        if (string.IsNullOrEmpty(model))
        {
            Debug.LogError("没有配置实体预设。");
            ready?.Invoke(false);
            return;
        }
        AddresableMge.Instance.LoadAssetAsyncI<GameObject>(model, handle =>
        {
            if (serial != loadSerial) return;
            // 安全：地址资源加载失败时保留菜单退出入口，不实例化空资源或写进度。
            if (handle.Status != UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded
                || handle.Result == null)
            {
                Debug.LogError($"实体预设加载失败：{model}。");
                ready?.Invoke(false);
                return;
            }
            if (body == null)
            {
                GameObject created = Object.Instantiate(handle.Result);
                Object.DontDestroyOnLoad(created);
                Player player = created.GetComponent<Player>();
                // 安全：没有玩家组件，或身份不是实体时，不留下这个对象。
                if (player == null || player.Identity != PlayerIdentity.Body)
                {
                    Debug.LogError(player == null ? "实体预设上没有玩家组件。" : "实体预设的身份不是实体。", created);
                    Object.Destroy(created);
                    ready?.Invoke(false);
                    return;
                }
                body = player;
            }
            ready?.Invoke(true);
        });
    }

    public void LoadScene(string sceneName)
    {
        SceneManager.LoadScene(sceneName);
    }
    /// <summary>
    /// 异步场景切换
    /// </summary>
    /// <param name="sceneName">场景名</param>
    /// <param name="callBack">回调</param>
    /// <param name="percentage">任务权重占比</param>
    public void LoadSceneAsync(string sceneName,UnityAction callBack,float percentage=1f)
    {
        AsyncOperation tion = SceneManager.LoadSceneAsync(sceneName);
        MonoPublicMgr.Instance.StartCoroutine(Load(tion,callBack,percentage));
    }

    IEnumerator Load(AsyncOperation ao,UnityAction action,float percentage)
    {
        while (!ao.isDone)
        {
            //事件分发，用于外部获取加载进度
            EventCenterSystem.Instance.EventTrigger<float>(E_EventEnum.E_LoadScene,ao.progress* percentage);
            yield return 0;
        }

        EventCenterSystem.Instance.EventTrigger<float>(E_EventEnum.E_LoadScene,1 * percentage);
        action?.Invoke();
    }
    /// <summary>
    /// 加载到游戏场景以及资源加载1
    /// </summary>
    /// <param name="name">场景名</param>
    /// <param name="resAndNum">加载资源名称和缓存池大小</param>

    /// <summary>旧入口会按名字预热缓存池再实例化玩家。新关卡流程不再调用；台阶物件留到逻辑收尾再清。</summary>
    public void LoadResToChangeSence(string name,Dictionary<string,int> resAndNum=null)
    {
        int task = 0;

        GameObject tobj = null;
        void ToStart()
        {
            if (task == 2)
            {

                GameObject created = GameObject.Instantiate(tobj);
                // 现有单角色场景由加载组装显式选目标，预设体 Awake 不再抢控制。
                InputControlMgr.Instance.BindPlayer(created.GetComponent<Player>());
                
                
                UIMgr.Instance.HideOneUI<LoadingPanel>();
                EventCenterSystem.Instance.EventTrigger<float>(E_EventEnum.E_LoadScene, 0.1f);
            }
        }
        UIMgr.Instance.ShowOneUI<LoadingPanel>();

        LoadSceneAsync(name, () =>
        {
            //print("场景切换成功");
            //台阶对象预热

            if (resAndNum != null)
            {
                foreach (var e in resAndNum)
                {
                    PoolMgr.Instance.Preload(e.Key, e.Value);
                }

            }

            task += 1;
            ToStart();
        }, 0.4f);


        //玩家加载
        AddresableMge.Instance.LoadAssetAsyncI<GameObject>(InputControlMgr.Instance.PlayerModleName, (obj) =>
        {
            tobj = obj.Result;

            task += 1;
            EventCenterSystem.Instance.EventTrigger<float>(E_EventEnum.E_LoadScene, 0.4f);
            ToStart();
        });
    }
}
