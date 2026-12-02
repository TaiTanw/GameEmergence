using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>从当前场景启动单关。正式入口已存在时，场景上的单关配件保持关闭。</summary>
[DisallowMultipleComponent]
public sealed class StandaloneLevelEntry : MonoBehaviour
{
    [SerializeField, Tooltip("可选。把单关专用音乐等配件放在这个默认禁用的直属子物体下。")]
    private GameObject standaloneContent;

    private void Start()
    {
        Scene scene = gameObject.scene;
        if (scene != SceneManager.GetActiveScene()) return;

        Main main = Main.Instance;
        // 正式进关时已有全局入口。只有直接启动的同一关重载时才能再次启用配件。
        if (main != null && main.StandaloneScenePath != scene.path) return;

        if (standaloneContent != null && (standaloneContent.transform.parent != transform || standaloneContent.activeSelf))
        {
            Debug.LogError("单关配件必须是本节点下默认禁用的直属子物体。", this);
            return;
        }

        if (main == null)
        {
            if (SceneLevelSetup.Current == null || SceneLevelSetup.Current.gameObject.scene != scene)
            {
                Debug.LogError("单关场景缺少本场景的 SceneLevelSetup。", this);
                return;
            }

            main = new GameObject("Main").AddComponent<Main>();
            main.StandaloneScenePath = scene.path;
            if (!SceneChangeMgr.Instance.EnterStandaloneLevel()) return;
        }

        if (standaloneContent != null) standaloneContent.SetActive(true);
    }
}
