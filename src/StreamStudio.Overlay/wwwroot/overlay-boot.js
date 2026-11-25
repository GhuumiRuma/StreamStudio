(function () {
  'use strict';
  var params = new URLSearchParams(window.location.search);
  var token = params.get('token') || '';
  var audio = !!window.obsstudio || params.get('audio') === '1';
  var root = document.getElementById('streamstudio-overlay-root');
  var renderer = window.StreamStudioOverlay.create(root, {
    audio: audio,
    animations: true,
    mediaUrl: function (id) { return '/media/' + encodeURIComponent(id) + '?token=' + encodeURIComponent(token); },
    soundFinished: function (id, success) {
      if (ws && ws.readyState === WebSocket.OPEN) { ws.send(JSON.stringify({ type: 'soundFinished', id: id, success: success })); }
    },
    version: window.StreamStudioOverlay.version
  });
  window.__ssRenderer = renderer;
  var ws = null;
  var stopped = false;
  var delay = 1000;

  function connect() {
    if (stopped) { return; }
    var scheme = location.protocol === 'https:' ? 'wss://' : 'ws://';
    var socket = ws = new WebSocket(scheme + location.host + '/overlay/ws?token=' + encodeURIComponent(token));
    var sink = function (body) { if (socket.readyState === WebSocket.OPEN) { socket.send(body); } };
    ws.onopen = function () {
      delay = 1000;
      window.__ssProblemSink = sink;
      if (window.__ssFlushProblems) { window.__ssFlushProblems(); }
      ws.send(JSON.stringify({ type: 'hello', obs: !!window.obsstudio, version: window.StreamStudioOverlay.version, width: window.innerWidth, height: window.innerHeight }));
    };
    ws.onmessage = function (event) { renderer.handleMessage(event.data); };
    // Once this socket is gone, problems wait in overlay-errors.js until the next one opens.
    ws.onclose = function () {
      if (window.__ssProblemSink === sink) { window.__ssProblemSink = null; }
      scheduleReconnect();
    };
    ws.onerror = function () { try { ws.close(); } catch (e) { } };
  }

  function scheduleReconnect() {
    if (stopped) { return; }
    window.setTimeout(connect, delay);
    delay = Math.min(5000, delay * 2);
  }

  window.addEventListener('beforeunload', function () { stopped = true; if (ws) { ws.close(); } renderer.destroy(); });
  connect();
})();
