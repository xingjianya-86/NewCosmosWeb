/* ============================================================================
 * 帝皇权杖δ-me13 · 场景 4.5/6：终幕前奏「星尘闭眼」
 * ----------------------------------------------------------------------------
 * 五步验证序列走完（权限核验通过）后、终幕 WELCOME 之前，全屏淡入一段
 * 视频过场（media/stardust.mp4，H.264 + AAC，约 8 秒），播完淡出再把画面
 * 交回 finale.play()。启动动画（有会话全片）与序列登录（认证成功后）共用。
 *
 * 行为约定：
 *   - C.video=false（app.ini SplashVideo=0）→ 直接返回，不播过场；
 *   - C.sound=false（app.ini SplashSound=0）→ 视频静音播放；
 *   - C.speed → 同步到 video.playbackRate，与整段动画倍速一致；
 *   - 跳过 / 异常收尾：play 期间挂在 A.state.waiters 上，tl.releaseAll()
 *     会立刻叫醒（暂停视频、摘浮层），绝不拖住 SplashGate；
 *   - 兜底：加载失败 / 播放被拒 / error 事件 / 超出 时长÷倍速+2.5s，
 *     一律当作本段结束，直接交给终幕，不黑屏不卡启动。
 *   - Web 端差异（浏览器自动播放策略）：play() 被拒（NotAllowedError 等）时
 *     先改静音重试一次，画面仍照常播放；静音重试仍失败才结束本段。
 *     （桌面端 WebView2 允许带声自动播放，无此分支；同步桌面端时保留本段。）
 * ========================================================================== */
(function () {
  'use strict'

  if (window.__NC_ANIM__ && window.__NC_ANIM__.__s_stardust__) return
  var A = window.__NC_ANIM__ = window.__NC_ANIM__ || {}
  A.__s_stardust__ = true
  A.scenes = A.scenes || {}

  var VIDEO_SRC = 'media/stardust.mp4'
  var FADE_MS = 360            // 与 splash.css 的 .dsu-stardust opacity 过渡一致
  var FALLBACK_BUFFER_MS = 2500
  var UNKNOWN_DURATION_S = 18  // 元数据一直没来时按这个时长封顶

  A.scenes.stardust = {
    /** @param {{ui:object, tl:object, C:object}} rt */
    play: function (rt) {
      var ui = rt.ui
      var tl = rt.tl
      var C = rt.C
      var state = A.state
      var host = ui.stardust
      var v = ui.stardustVideo
      if (!host || !v || !C.video || state.finished || state.skipped) return Promise.resolve()

      return new Promise(function (resolve) {
        var done = false
        var capTimer = null
        var root = document.getElementById(A.ROOT_ID)
        var rate = Math.min(3, Math.max(0.35, Number(C.speed) || 1))

        function onEnded() { finish() }
        function onError() { finish() }
        function onMeta() {
          /* 设 src 触发的 load() 会把 playbackRate 复位成 1，元数据就绪后再上一次倍速 */
          v.playbackRate = rate
          armCap()
        }
        function onRelease() {
          /* 跳过 / finish：立刻收尾，不等淡出 */
          if (done) return
          done = true
          off()
          cleanup()
          stopVideo()
          resolve()
        }
        function off() {
          if (capTimer) { clearTimeout(capTimer); capTimer = null }
          v.removeEventListener('ended', onEnded)
          v.removeEventListener('error', onError)
          v.removeEventListener('loadedmetadata', onMeta)
          var i = state.waiters.indexOf(onRelease)
          if (i >= 0) state.waiters.splice(i, 1)
        }
        function cleanup() {
          host.classList.remove('dsu-in')
          if (root) root.classList.remove('dsu-stardust-on')
        }
        function stopVideo() {
          try { v.pause() } catch (e) { /* noop */ }
          try { v.removeAttribute('src'); v.load() } catch (e) { /* noop */ }
        }
        function armCap() {
          if (done) return
          if (capTimer) clearTimeout(capTimer)
          var dur = (isFinite(v.duration) && v.duration > 0) ? v.duration : UNKNOWN_DURATION_S
          capTimer = setTimeout(finish, Math.round(dur * 1000 / rate) + FALLBACK_BUFFER_MS)
        }
        function finish() {
          if (done) return
          done = true
          off()
          if (state.finished || state.skipped) { cleanup(); stopVideo(); resolve(); return }
          /* 播完先淡出浮层，再交回终幕（期间再按 SKIP 由 tl.wait 立刻放行） */
          cleanup()
          tl.wait(FADE_MS + 40).then(function () {
            stopVideo()
            resolve()
          })
        }

        state.waiters.push(onRelease)
        if (root) root.classList.add('dsu-stardust-on')
        host.classList.add('dsu-in')

        /* 声音跟随 SplashSound；倍速跟随 SplashSpeed */
        v.muted = !C.sound
        v.volume = 0.85
        v.defaultPlaybackRate = rate
        v.playbackRate = rate
        v.addEventListener('ended', onEnded)
        v.addEventListener('error', onError)
        v.addEventListener('loadedmetadata', onMeta)
        try { v.currentTime = 0 } catch (e) { /* 未加载时忽略 */ }
        v.src = VIDEO_SRC
        armCap()

        /* Web 端：先按配置带声播放；被浏览器自动播放策略拒绝则改静音重试一次
           （画面照常播放），静音仍失败 / 解码失败才按本段结束进终幕。 */
        function tryPlay(allowMuteFallback) {
          if (done) return
          var p = null
          var threw = false
          try { p = v.play() } catch (e) { threw = true }
          if (threw) {
            if (allowMuteFallback && !v.muted) { v.muted = true; tryPlay(false); return }
            finish()
            return
          }
          if (p && typeof p.then === 'function') {
            p.catch(function () {
              if (done) return
              if (allowMuteFallback && !v.muted) { v.muted = true; tryPlay(false); return }
              finish()
            })
          }
          /* p 为 undefined（很旧的内核不返回 Promise）：不阻塞，交给 ended / 封顶定时器收尾 */
        }
        tryPlay(true)
      })
    }
  }
})()
