import Foundation

/// 웹 플레이어 페이지에 심는 작은 스크립트: 재생 속도와 음높이 유지만 `<video>`에 건다.
///
/// EQ·필터는 여기서 하지 않는다. YouTube는 MSE(blob:)로 재생하는데, WebKit은 이 소리를
/// Web Audio(`createMediaElementSource`)로 넘겨주지 않아 그래프에 0만 들어온다(2026-12 측정:
/// 그래프는 running, 발진기 시험은 rms 0.7, 영상 소리는 rms 0). 그래프를 붙이면 음악이 꺼질 수 있어서,
/// EQ·필터는 앱 쪽에서 Core Audio 프로세스 탭으로 처리한다(`NativeAudioFX`).
enum AudioFXScript {
    static let source = #"""
    (function(){
      if (window.__protoFX) return;
      var config = null;
      function videoEl(){ return document.querySelector('#movie_player video') || document.querySelector('video'); }
      function player(){ return document.getElementById('movie_player'); }

      function applyRate(c){
        var v = videoEl();
        if (!v || !c) return;
        try { v.preservesPitch = c.preservesPitch; v.webkitPreservesPitch = c.preservesPitch; } catch (e) {}
        if (Math.abs(v.playbackRate - c.rate) > 0.001) {
          var p = player();
          try { if (p && p.setPlaybackRate) p.setPlaybackRate(c.rate); } catch (e) {}
          if (Math.abs(v.playbackRate - c.rate) > 0.001) v.playbackRate = c.rate;
        }
      }

      window.__protoFX = function(json){
        try { config = typeof json === 'string' ? JSON.parse(json) : json; applyRate(config); return 'ok'; }
        catch (e) { return 'error'; }
      };

      // 곡이 바뀌거나 YouTube가 속도를 되돌리면 다시 건다
      ['playing', 'loadedmetadata', 'ratechange'].forEach(function(name){
        document.addEventListener(name, function(){ applyRate(config); }, true);
      });

      // 시험용: 재생 위치·속도·음높이 유지
      window.__protoFXProbe = function(){
        var v = videoEl();
        return { rate: v ? v.playbackRate : null, pitch: v ? v.preservesPitch : null,
                 time: v ? v.currentTime : null, paused: v ? v.paused : null, ended: v ? v.ended : null };
      };
    })();
    """#
}
