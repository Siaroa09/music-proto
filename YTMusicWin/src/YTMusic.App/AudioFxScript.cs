namespace YTMusic.App;

/// <summary>
/// 이퀄라이저·소리 필터를 거는 페이지 스크립트 (Windows판 전용).
///
/// Mac은 YouTube 플레이어를 WebKit에서 돌리는데, WebKit은 MSE로 재생하는 영상 소리를 Web Audio로 넘겨주지 않아
/// (그래프에 0만 들어온다) 앱 밖에서 Core Audio 프로세스 탭으로 처리한다. Windows판은 WebView2(Chromium)라서
/// <c>createMediaElementSource</c>가 MSE 소리도 그대로 넘겨준다(브라우저 EQ 확장들이 쓰는 길). 그래서 페이지 안에서 처리한다.
///
/// 그래프 (Mac AudioFXChain과 같은 순서):
/// 영상 → 앞 이득(프리앰프 + 필터 보정) → 채널(그대로·모노·노래방) → 10밴드 EQ → 디스토션 → 음색(하이패스·로우패스)
/// → 잔향(합성한 임펄스 응답) → 8D 회전 → LP 잡음 → 리미터 → 측정 → 출력
///
/// 안전 장치 (Mac과 같은 생각):
/// - EQ도 필터도 안 쓰면 그래프를 만들지 않는다. 한 번 만든 그래프는 되돌릴 수 없어서(영상 소리가 그래프로만 나간다)
///   끌 때는 모든 단을 중립으로 둔다.
/// - 그래프를 붙였는데 이 곡에서 소리를 한 번도 받지 못한 채 6초를 재생하면 "silent"를 알린다. 앱은 소리 처리를 끄고
///   페이지를 새로 열어 원래 소리로 돌린다. (곡 앞의 무음이나 조용한 간주에는 걸리지 않게, 한 번이라도 소리가 들어왔으면 판단하지 않는다)
/// - 상태를 앱에 알린다: bypass(그래프 없음) / running / suspended / waiting(아직 영상 없음) / silent / error:…
/// </summary>
public static class AudioFxScript
{
    public const string Source = """
        (function(){
          if (window.top !== window || window.__protoFX) return;
          var bridge = window.chrome && window.chrome.webview;
          var config = null, graph = null, state = '', blocked = false, testMute = false;
          var FREQS = [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

          function report(s){
            if (s === state) return;
            state = s;
            try { if (bridge) bridge.postMessage({ fx: s }); } catch (e) {}
          }
          function video(){ return document.querySelector('#movie_player video') || document.querySelector('video'); }
          function db(x){ return Math.pow(10, x / 20); }
          function logLerp(from, to, t){ return Math.exp(Math.log(from) + (Math.log(to) - Math.log(from)) * t); }
          function needed(c){
            if (!c) return false;
            var eq = c.eqEnabled && (Math.abs(c.preamp) > 0.01 || c.gains.some(function(g){ return Math.abs(g) > 0.01; }));
            return eq || (c.effect && c.effect !== 'none');
          }

          // 필터 값 (Mac EffectSpec과 같은 값. 잔향은 AVAudioUnitReverb 프리셋 대신 길이·감쇠로 합성한다)
          var SPECS = {
            none: {},
            concertHall: { reverb: 'hall', wet: 0.30 },
            arena: { highPass: 50, reverb: 'arena', wet: 0.40 },
            jazzClub: { reverb: 'room', wet: 0.25 },
            studio: { reverb: 'small', wet: 0.15 },
            cathedral: { reverb: 'cathedral', wet: 0.45 },
            radio: { highPass: 320, lowPass: 3600, drive: 0.12, shape: 3, mode: 1, gainDB: 2 },
            telephone: { highPass: 450, lowPass: 3000, drive: 0.25, shape: 5, mode: 1, gainDB: 3 },
            vinyl: { highPass: 35, lowPass: 9000, drive: 0.05, shape: 2, crackle: 1 },
            nextRoom: { lowPass: 650, reverb: 'room', wet: 0.20, gainDB: -2 },
            underwater: { lowPass: 380, reverb: 'chamber', wet: 0.40 },
            eightD: { reverb: 'mediumHall', wet: 0.18, panRate: 0.11, panDepth: 0.95 },
            karaoke: { mode: 2 }
          };
          // 잔향 종류: [길이(초), 감쇠(클수록 빨리), 미리 지연(초), 높은 소리 감쇠(0~1)]
          var REVERBS = {
            small: [0.45, 7, 0.004, 0.35], room: [1.0, 5, 0.010, 0.45], chamber: [1.4, 4, 0.012, 0.55],
            mediumHall: [1.8, 3.5, 0.015, 0.45], hall: [2.6, 3, 0.020, 0.40], arena: [3.5, 2.6, 0.030, 0.45],
            cathedral: [6.0, 2.0, 0.035, 0.50]
          };

          function impulse(ctx, kind){
            var r = REVERBS[kind], rate = ctx.sampleRate, length = Math.floor(r[0] * rate), pre = Math.floor(r[2] * rate);
            var buffer = ctx.createBuffer(2, length + pre, rate);
            for (var ch = 0; ch < 2; ch++) {
              var data = buffer.getChannelData(ch), last = 0, seed = ch ? 0x1234567 : 0x7654321;
              for (var i = 0; i < length; i++) {
                seed ^= seed << 13; seed ^= seed >>> 17; seed ^= seed << 5;
                var noise = ((seed >>> 0) / 4294967296) * 2 - 1;
                last += (noise - last) * (1 - r[3]);          // 높은 소리가 빨리 사라지게 (한 극 저역 통과)
                data[pre + i] = last * Math.exp(-r[1] * i / rate);
              }
            }
            return buffer;
          }

          function shapeCurve(k){
            var n = 2048, curve = new Float32Array(n), norm = Math.tanh(k);
            for (var i = 0; i < n; i++) { var x = i / (n - 1) * 2 - 1; curve[i] = Math.tanh(k * x) / norm; }
            return curve;
          }

          function crackleBuffer(ctx){
            // Mac과 같은 세기: 아주 작은 히스 + 드문 딸깍 (2초를 반복)
            var rate = ctx.sampleRate, buffer = ctx.createBuffer(2, rate * 2, rate), seed = 0x9E3779B9;
            function rnd(){ seed ^= seed << 13; seed ^= seed >>> 17; seed ^= seed << 5; return (seed >>> 0) / 4294967296; }
            var l = buffer.getChannelData(0), r = buffer.getChannelData(1);
            for (var i = 0; i < l.length; i++) {
              var hiss = (rnd() * 2 - 1) * 0.0006;
              var click = rnd() < 0.00025 ? (rnd() * 2 - 1) * 0.1 : 0;
              l[i] = hiss + click; r[i] = hiss + click * 0.8;
            }
            return buffer;
          }

          function build(v){
            var Ctx = window.AudioContext || window.webkitAudioContext;
            var ctx = new Ctx({ latencyHint: 'playback' });
            var g = { ctx: ctx, element: v, reverbKind: null, shape: null, sawSound: false, quiet: 0 };
            g.source = ctx.createMediaElementSource(v);
            g.inputMeter = ctx.createAnalyser(); g.inputMeter.fftSize = 2048;
            g.source.connect(g.inputMeter);
            g.pre = ctx.createGain();
            g.source.connect(g.pre);

            // 채널: 그대로 / 모노 / 노래방(가운데 목소리를 빼고 140Hz 아래 저음은 남김)
            g.split = ctx.createChannelSplitter(2);
            g.merge = ctx.createChannelMerger(2);
            g.pre.connect(g.split);
            g.ll = ctx.createGain(); g.rl = ctx.createGain(); g.lr = ctx.createGain(); g.rr = ctx.createGain();
            g.split.connect(g.ll, 0); g.split.connect(g.lr, 0); g.split.connect(g.rl, 1); g.split.connect(g.rr, 1);
            g.ll.connect(g.merge, 0, 0); g.rl.connect(g.merge, 0, 0); g.lr.connect(g.merge, 0, 1); g.rr.connect(g.merge, 0, 1);
            g.mid = ctx.createGain(); g.mid.gain.value = 0.5;
            g.split.connect(g.mid, 0); g.split.connect(g.mid, 1);
            g.bassLow = ctx.createBiquadFilter(); g.bassLow.type = 'lowpass'; g.bassLow.frequency.value = 140; g.bassLow.Q.value = 0.707;
            g.bass = ctx.createGain(); g.bass.gain.value = 0;
            g.mid.connect(g.bassLow); g.bassLow.connect(g.bass);
            g.bass.connect(g.merge, 0, 0); g.bass.connect(g.merge, 0, 1);

            // 10밴드 EQ: 양끝은 셸빙, 가운데는 한 옥타브 폭 피킹 (Mac AVAudioUnitEQ와 같은 배치)
            g.bands = FREQS.map(function(f, i){
              var b = ctx.createBiquadFilter();
              b.type = i === 0 ? 'lowshelf' : i === FREQS.length - 1 ? 'highshelf' : 'peaking';
              b.frequency.value = f; b.Q.value = 1.414; b.gain.value = 0;
              return b;
            });
            var node = g.merge;
            g.bands.forEach(function(b){ node.connect(b); node = b; });

            // 디스토션: 젖은 몫만큼 섞는다
            g.shaper = ctx.createWaveShaper(); g.shaper.oversample = '2x';
            g.driveWet = ctx.createGain(); g.driveDry = ctx.createGain();
            g.driveOut = ctx.createGain();
            node.connect(g.shaper); g.shaper.connect(g.driveWet); g.driveWet.connect(g.driveOut);
            node.connect(g.driveDry); g.driveDry.connect(g.driveOut);

            // 음색: 디스토션 뒤 (디스토션이 만든 저음·고음까지 깎아야 전화·라디오처럼 들린다)
            g.highPass = ctx.createBiquadFilter(); g.highPass.type = 'highpass'; g.highPass.frequency.value = 10;
            g.lowPass = ctx.createBiquadFilter(); g.lowPass.type = 'lowpass'; g.lowPass.frequency.value = ctx.sampleRate / 2;
            g.driveOut.connect(g.highPass); g.highPass.connect(g.lowPass);

            // 잔향
            g.convolver = ctx.createConvolver();
            g.wet = ctx.createGain(); g.dry = ctx.createGain(); g.space = ctx.createGain();
            g.lowPass.connect(g.dry); g.dry.connect(g.space);
            g.lowPass.connect(g.convolver); g.convolver.connect(g.wet); g.wet.connect(g.space);

            // 8D: 좌우로 천천히 도는 패닝 (LFO가 pan 값을 흔든다)
            g.panner = ctx.createStereoPanner();
            g.lfo = ctx.createOscillator(); g.lfo.type = 'sine'; g.lfo.frequency.value = 0.11;
            g.lfoDepth = ctx.createGain(); g.lfoDepth.gain.value = 0;
            g.lfo.connect(g.lfoDepth); g.lfoDepth.connect(g.panner.pan); g.lfo.start();
            g.space.connect(g.panner);

            // LP 잡음
            g.noise = ctx.createBufferSource(); g.noise.buffer = crackleBuffer(ctx); g.noise.loop = true;
            g.noiseGain = ctx.createGain(); g.noiseGain.gain.value = 0;
            g.noise.connect(g.noiseGain); g.noise.start();
            g.mix = ctx.createGain();
            g.panner.connect(g.mix); g.noiseGain.connect(g.mix);

            // 리미터 → 측정 → 출력
            g.limiter = ctx.createDynamicsCompressor();
            g.limiter.knee.value = 0; g.limiter.attack.value = 0.002; g.limiter.release.value = 0.12;
            g.mix.connect(g.limiter);
            g.outputMeter = ctx.createAnalyser(); g.outputMeter.fftSize = 2048;
            // 왼쪽만 따로 잰다: 노래방처럼 좌우가 반대 위상이면 둘을 섞어 재는 측정기에서는 0으로 보인다
            g.outSplit = ctx.createChannelSplitter(2);
            g.leftMeter = ctx.createAnalyser(); g.leftMeter.fftSize = 2048;
            g.limiter.connect(g.outSplit); g.outSplit.connect(g.leftMeter, 0);
            g.out = ctx.createGain();
            g.limiter.connect(g.outputMeter); g.limiter.connect(g.out);
            g.out.connect(ctx.destination);
            return g;
          }

          function apply(g, c){
            var t = g.ctx.currentTime, on = needed(c);
            var spec = (c && SPECS[c.effect]) || SPECS.none;
            var amount = on ? Math.max(0, Math.min(1, c.amount)) : 0;
            var eq = on && c.eqEnabled;
            function set(param, value){ param.setTargetAtTime(value, t, 0.03); }

            set(g.pre.gain, db((eq ? c.preamp : 0) + (spec.gainDB || 0) * amount));
            var mode = on ? (spec.mode || 0) : 0;
            var m = [[1, 0, 0, 1, 0], [0.5, 0.5, 0.5, 0.5, 0], [0.5, -0.5, -0.5, 0.5, 1]][mode];
            set(g.ll.gain, m[0]); set(g.rl.gain, m[1]); set(g.lr.gain, m[2]); set(g.rr.gain, m[3]); set(g.bass.gain, m[4]);
            g.bands.forEach(function(b, i){ set(b.gain, eq ? c.gains[i] : 0); });

            var drive = (spec.drive || 0) * amount;
            if (spec.shape && g.shape !== spec.shape) { g.shaper.curve = shapeCurve(spec.shape); g.shape = spec.shape; }
            set(g.driveWet.gain, drive); set(g.driveDry.gain, 1 - drive);

            set(g.highPass.frequency, spec.highPass ? logLerp(10, spec.highPass, amount) : 10);
            var nyquist = g.ctx.sampleRate / 2;
            set(g.lowPass.frequency, spec.lowPass ? logLerp(nyquist, spec.lowPass, amount) : nyquist);

            var wet = spec.reverb ? (spec.wet || 0) * amount : 0;
            // 같은 잔향을 다시 넣으면 꼬리가 끊겨 소리가 튄다: 종류가 바뀔 때만 새로 만든다
            if (spec.reverb && g.reverbKind !== spec.reverb) { g.convolver.buffer = impulse(g.ctx, spec.reverb); g.reverbKind = spec.reverb; }
            set(g.wet.gain, wet); set(g.dry.gain, 1 - wet);

            g.lfo.frequency.value = spec.panRate || 0.11;
            set(g.lfoDepth.gain, (spec.panDepth || 0) * amount);
            set(g.noiseGain.gain, (spec.crackle || 0) * amount);

            // 리미터: 무언가 바꿀 때만 (평탄·없음이면 1:1로 그대로 통과)
            g.limiter.threshold.value = on ? -1 : 0;
            g.limiter.ratio.value = on ? 20 : 1;
            g.out.gain.value = testMute ? 0 : 1;
        }

          function rms(analyser){
            var data = new Float32Array(analyser.fftSize);
            analyser.getFloatTimeDomainData(data);
            var sum = 0;
            for (var i = 0; i < data.length; i++) sum += data[i] * data[i];
            return Math.sqrt(sum / data.length);
          }

          function ensure(){
            if (blocked) { report('blocked'); return; }
            var v = video();
            if (!needed(config) && !graph) { report('bypass'); return; }
            if (!v) { report('waiting'); return; }
            try {
              if (!graph || graph.element !== v) graph = build(v);
              apply(graph, config);
              if (graph.ctx.state === 'suspended') graph.ctx.resume().catch(function(){});
              report(graph.ctx.state === 'running' ? (needed(config) ? 'running' : 'neutral') : graph.ctx.state);
            } catch (e) {
              report('error:' + (e && e.message ? e.message : e));
            }
          }

          // 앱이 부른다: 설정 한 벌 (JSON). blocked면 그래프를 만들지 않는다.
          window.__protoFX = function(json){
            try {
              config = typeof json === 'string' ? JSON.parse(json) : json;
              blocked = !!(config && config.blocked);
              ensure();
              return state;
            } catch (e) { return 'error'; }
          };

          // 곡이 바뀌거나 재생이 시작되면 다시 확인한다 (영상 요소가 새로 생겼을 수 있다)
          ['playing', 'loadedmetadata', 'play'].forEach(function(name){
            document.addEventListener(name, function(){ if (config) ensure(); }, true);
          });
          // 새 곡: 소리를 받았는지 다시 센다
          document.addEventListener('loadedmetadata', function(){ if (graph) { graph.sawSound = false; graph.quiet = 0; } }, true);

          // 안전 장치: 이 곡에서 그래프로 소리가 한 번도 안 들어온 채 6초를 재생하면 알린다 (앱이 원래 소리로 돌린다)
          setInterval(function(){
            var g = graph, v = video();
            if (!g || !v) return;
            if (rms(g.inputMeter) > 1e-6) { g.sawSound = true; g.quiet = 0; return; }
            if (g.sawSound || v.paused || v.ended || v.muted || v.volume === 0 || v.readyState < 3 || g.ctx.state !== 'running') return;
            g.quiet += 0.5;
            if (g.quiet >= 6) report('silent');
          }, 500);

          // 시험용: 들어오는·나가는 소리 크기와 단 값. mute면 출력만 끈다 (측정은 그대로).
          window.__protoFXProbe = function(options){
            if (options && 'mute' in options) { testMute = !!options.mute; if (graph) graph.out.gain.value = testMute ? 0 : 1; }
            var g = graph;
            return {
              state: state,
              hasGraph: !!g,
              context: g ? g.ctx.state : null,
              input: g ? rms(g.inputMeter) : null,
              output: g ? rms(g.outputMeter) : null,
              left: g ? rms(g.leftMeter) : null,
              lowPass: g ? g.lowPass.frequency.value : null,
              highPass: g ? g.highPass.frequency.value : null
            };
          };
        })();
        """;
}
