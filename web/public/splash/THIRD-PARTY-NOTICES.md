# 第三方素材与许可声明（启动动画）

本目录是 [dsh-startup-screen](https://github.com/6shenhonghong9/dsh-startup-screen)
（MIT License，© 沈宏宏）的**二次开发版本**，供「帝皇权杖δ-me13 社会救助管理系统」启动画面使用。
原始许可证全文见同目录 `UPSTREAM-LICENSE.txt`。

## 本仓库相对上游的改动

| 文件 | 改动 |
|---|---|
| `splash.js` | **2026-11-15 拆分为编排器**（逻辑移入 `core\*.js` 与 `scenes\*.js`，逐字迁移，播放时序与对外 API 不变）。原改动保留：① 移除上游 DeepSeek 鲸鱼 SVG 路径标识，改为本系统吉祥物 `img/mascot.png`；② 品牌块 / 终幕标识 / 页脚 / 元信息行改为 `window.__DSH_STARTUP__` 可配置；③ 音频素材加载路径由 Host 路由 `/dsh-startup/asset/` 改为同目录相对路径，**现优先读嵌入包 `core/anim-audio-assets.js`**；④ 五步序列的中文主字与日志改为本系统语境，**英文副标题未改**（与真声素材内容对齐）；⑤ 默认配置改为本系统文案，配置缺失时也不会露出第三方品牌。**2026-12-15 起在五步验证之后、终幕之前调用 `scenes/scene-stardust.js` 播放星尘闭眼视频。** |
| `core\anim-config.js` 等 7 个 | **新增（2026-11-15 拆分）**：核心引擎——配置/DOM/音效/台词/标题栏同步/时间线/统一收尾；逻辑自 `splash.js` 逐字迁移。2026-12-15：`DEFAULTS` 增 `video: true`（星尘闭眼视频，Web 端对应 `config.js` 的 `video`）。 |
| `scenes\scene-*.js`（6 个） | **新增（2026-11-15 拆分）**：五幕场景（黑幕 / 洗白 / 档案底板 / **五步验证序列（含 STEPS 台词脚本）** / 终幕），启动动画与序列登录共用；2026-12-15 新增终幕前奏 `scene-stardust.js`。 |
| `core\anim-audio-assets.js` | **生成文件（2026-11-15）**：`Scripts\prepare_splash_audio.ps1` 将 `audio\*.mp3` 转 base64 data URI 内嵌（mp3 零请求）。**素材字节未改，本文件与 `audio\` 内素材适用同一权利声明**；删除音频时同步删除本文件即可。2026-12-15 随 `line-6.mp3` 更新重新生成。 |
| `login.html` / `login.js` / `login.css` | **新增（2026-11-15 序列登录）**：整页登录——复用 core/scenes，五步验证序列即登录流程，第 2 步嵌账号密码表单，认证结果由桥接回执驱动；失败回表单重试，故障回落后经典登录页。**Web 版（2026-11-24）**：宿主由 MAUI 换成浏览器 iframe，认证改由父页面 `LoginSequenceOverlay.vue` 调真实登录接口后经 `postMessage` 回执；`login.css` 末尾另加 2026-12-14 现代圆角主题令牌覆盖。2026-12-15：认证成功后、终幕前插入星尘闭眼视频。 |
| `config.js` | **新增（Web 版 2026-11-24）**：Web 端没有桌面端 C# 每次启动生成的本地配置，改为固定文案（不写任何凭据/用户名）；`video: true` 控制星尘闭眼视频、`sound` 控制音效。 |
| `scenes\scene-stardust.js`、`media\stardust.mp4` | **新增（2026-12-15 终幕前奏，Web 端 2026-12-16 同步）**：五步验证走完、终幕 WELCOME 之前全屏淡入播放约 8 秒的「星尘闭眼」视频过场（启动动画与序列登录共用，`config.js` 的 `video: false` 可关闭；`sound: false` 时静音；`speed` 同步到 `playbackRate`）。**Web 端差异**：浏览器自动播放策略可能拒绝带声 `play()`，被拒时改静音重试一次，画面照常播放。视频文件 `media\stardust.mp4` 取自 [muning0214/dsh-custom-splash](https://github.com/muning0214/dsh-custom-splash) 的 `assets/stardust.mp4`（1280×720 H.264/AAC，8.06s）——**该仓库 README 明确 `assets/` 动画片段不在 MIT 许可范围内，属第三方动画素材，版权归原作者所有，随仓库附带仅用于演示，公开分发或商用需自行替换为有权利的素材**。片中角色为社区二创的 DeepSeek「鲸鱼娘 / 大肥鱼」形象，**非 DeepSeek 官方形象**（社区仓库多标注为非商业 CC BY-NC-SA 4.0）。 |
| `splash.css` | 原样（仅注释保留）；Web 版为冷灰蓝主题令牌（`#f5f6f8` 等）；2026-12-15 追加终幕前奏视频浮层 `.dsu-stardust*` 样式，`.dsu-dots` 改为品牌欢迎语文本、`.dsu-logo.dsu-in` 高度 132px。 |
| `app.css` | 新增：铺满窗口、黑底兜底、揭幕底板与登录页同源。 |
| `bridge.js` | **Web 版（2026-11-24 改写）**：动画结束 / 脚本异常 / 序列登录消息 → `window.parent.postMessage`（不再使用 `newcosmos-splash://` 自定义协议），`splash-intent` 统一答 `full`；对外保留 `__NC_BRIDGE__` 的 `report / send / on / dispatch` 与父页面 `dispatch` 派发通道。 |
| `splash.html` | 新增：挂载点与脚本顺序（结构沿用上游 `preview/index.html`，去掉设置面板与假界面；2026-11-15 起按 core/scenes 顺序引入；2026-12-15 起在终幕前引入 `scene-stardust.js`）。 |
| `audio/*.mp3` | 台词 6 段 + 音效 2 段；2026-11-15 起运行时默认走嵌入包，本目录为生成来源。**2026-12-15（Web 端 2026-12-16 同步）：`line-6.mp3`（终幕欢迎语）由原 0.65 秒版换为自生成的「Welcome to New Cosmos.」**（edge-tts `en-US-AriaNeural` 合成、裁至 1.98 秒、-3.5dB 对齐其余台词、192kbps 重编码），同步重生成 `core\anim-audio-assets.js`。旧版存桌面端仓库 `backup\…_启动动画加星尘闭眼\Resources\Splash\audio\` 备查。 |

## 权利与风险提示（来自上游 README，务必知悉）

1. 上游的 MIT 许可**仅覆盖作者原创的代码与文案**；
2. 上游 README 明确说明：视觉风格参考自动画作品，**音频素材（人声与音效）取自第三方视频，
   相关权利归原权利人所有，未获得任何授权或背书**；其中 `line-6.mp3`（1.98 秒自制落幕词）
   为 edge-tts 合成，另一版 3.73 秒落幕词据上游 `AUDIO-FIELDS.md` 为 XTTS-v2 克隆合成；
3. 上游 README 声明**未授权任何商业用途**，二次创作与商业使用的风险由使用者自行承担。

本系统的处理方式：

- 代码与文案：可依 MIT 使用，保留上游署名（见上表与 `UPSTREAM-LICENSE.txt`）；
- 品牌：文字品牌已全量替换为本系统文案，不再出现 DeepSeek / Harness 品牌字样与上游标识；
  仅 `media\stardust.mp4` 这段第三方二创视频可能含社区「鲸鱼娘 / 大肥鱼」形象（非 DeepSeek 官方形象），
  不在 MIT 授权范围内；
- 音频：按使用方决定打包原 mp3，**Web 端可通过 `config.js` 的 `sound: false`（桌面端 `config/app.ini` 的 `SplashSound=0`）一键静音**，
  以便在需要时以纯视觉方式分发；
- 终幕前奏视频：按使用方决定打包 `media\stardust.mp4`（第三方 AI 生成素材，不在 MIT 许可内，见上表）；
  **Web 端可通过 `config.js` 的 `video: false`（桌面端 `app.ini` 的 `SplashVideo=0`）一键跳过**，或删除本目录 `media/` 下的该文件
  （脚本检测不到视频会自动跳过、直接进入终幕），以便在需要时以不含第三方视频的方式分发；
- 若权利方提出异议，删除本目录 `audio/` 与 `core/anim-audio-assets.js` 即可完全去除音频，
  动画其余部分不受影响（脚本在素材缺失时会自动退回 WebAudio 合成音效）；
  视频同理：删除 `media\stardust.mp4` 并把 `video: false` 即可完全去除该段，终幕与其余动画不受影响。
