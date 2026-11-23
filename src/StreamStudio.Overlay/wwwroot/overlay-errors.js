// Tells Stream Studio about script problems in the overlay page, over the overlay's own connection, so they land in the
// log on this PC. Until that connection is up, up to five are kept and sent as soon as it is.
(function () {
  'use strict';
  var limit = 20;
  var sent = 0;
  var waiting = [];

  function send(body) {
    if (typeof window.__ssProblemSink === 'function') {
      window.__ssProblemSink(body);
    } else if (waiting.length < 5) {
      waiting.push(body);
    }
  }

  function report(kind, message, file, line, column) {
    if (sent >= limit) { return; }
    sent++;
    send(JSON.stringify({
      type: 'scriptProblem',
      kind: kind,
      message: String(message == null ? '' : message).slice(0, 300),
      file: String(file == null ? '' : file).slice(0, 300),
      line: line | 0,
      column: column | 0
    }));
  }

  // Only an Error's own name and message are sent: a rejected value can be anything, including text the page was handling.
  function describeReason(reason) {
    return reason instanceof Error ? reason.name + ': ' + reason.message : typeof reason;
  }

  window.__ssFlushProblems = function () {
    var now = waiting;
    waiting = [];
    now.forEach(send);
  };
  window.addEventListener('error', function (event) { report('error', event.message, event.filename, event.lineno, event.colno); });
  window.addEventListener('unhandledrejection', function (event) {
    var reason = event.reason;
    report('promise', describeReason(reason), '', 0, 0);
  });
})();
