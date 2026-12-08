using System.Net;

namespace LTools.Features.Web;

/// <summary>
/// Web 应用的内置外壳、登录页、样式与运行时脚本。
/// </summary>
/// <remarks>
/// <para>
/// 放在 C# 常量里而不是嵌入资源：内容要跟路由 / CSP / 指令表一起改，放同一个文件里不容易分叉；
/// 也省掉「发布后资源没拷过去」这类问题。
/// </para>
/// <para>
/// 用户 HTML 只插进 body 的容器，不拼任何用户数据：初始状态走 <c>/state</c>，页面壳只带
/// CSRF 令牌与角色。所有动态内容由 runtime.js 用 <c>textContent</c> / <c>value</c> 写入，
/// 不用 <c>innerHTML</c> 塞数据。
/// </para>
/// </remarks>
internal static class WebAppAssets
{
    /// <summary>套上完整 HTML 外壳；<paramref name="html"/> 是用户写的 body 片段。</summary>
    public static string Shell(string title, string key, string html, string csrf, bool readOnly)
    {
        string safeTitle = WebUtility.HtmlEncode(title);
        string role = readOnly ? "viewer" : "operator";
        return $"""
            <!doctype html>
            <html lang="zh-CN">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="lt-csrf" content="{WebUtility.HtmlEncode(csrf)}">
            <meta name="lt-role" content="{role}">
            <base href="/app/{WebUtility.HtmlEncode(key)}/">
            <title>{safeTitle}</title>
            <link rel="stylesheet" href="style.css">
            </head>
            <body>
            <div id="lt-app">
            {html}
            </div>
            <div id="lt-toast" role="status" aria-live="polite"></div>
            <script src="runtime.js"></script>
            </body>
            </html>
            """;
    }

    /// <summary>登录页：只显示应用名与表单，不泄露页面内容。</summary>
    public static string Login(string title, bool withUser, string? error)
    {
        string safeTitle = WebUtility.HtmlEncode(title);
        string userField = withUser
            ? """
              <label>用户名<input name="user" autocomplete="username" autofocus required></label>
              """
            : "";
        string passwordField = withUser
            ? """<label>密码<input name="password" type="password" autocomplete="current-password" required></label>"""
            : """<label>访问密码<input name="password" type="password" autocomplete="current-password" autofocus required></label>""";
        string errorHtml = string.IsNullOrWhiteSpace(error)
            ? ""
            : $"""<p class="lt-error">{WebUtility.HtmlEncode(error)}</p>""";

        return $"""
            <!doctype html>
            <html lang="zh-CN">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{safeTitle} · 登录</title>
            <link rel="stylesheet" href="style.css">
            </head>
            <body class="lt-login">
            <form class="lt-card" method="post" action="login">
            <h1>{safeTitle}</h1>
            {errorHtml}
            {userField}
            {passwordField}
            <button type="submit">进入</button>
            </form>
            </body>
            </html>
            """;
    }

    /// <summary>基础样式：够用、窄屏不挤，不引前端框架。</summary>
    public const string Css = """
        :root { color-scheme: light dark; }
        * { box-sizing: border-box; }
        body {
          margin: 0; padding: 16px; font: 15px/1.5 "Segoe UI", system-ui, sans-serif;
          color: #1b1b1f; background: #f6f6f8;
        }
        #lt-app { max-width: 720px; margin: 0 auto; }
        h1 { font-size: 20px; margin: 0 0 12px; }
        input, select, textarea, button {
          font: inherit; padding: 8px 10px; border-radius: 8px; border: 1px solid #c9c9d1;
          background: #fff; color: inherit; min-width: 0;
        }
        button { cursor: pointer; background: #2f6feb; border-color: #2f6feb; color: #fff; }
        button[aria-busy="true"] { opacity: .6; cursor: progress; }
        label { display: block; margin: 8px 0; }
        label input { display: block; width: 100%; margin-top: 4px; }
        ul { padding-left: 20px; }
        .lt-login { display: flex; align-items: center; justify-content: center; min-height: 80vh; }
        .lt-card { width: min(360px, 100%); background: #fff; padding: 20px; border-radius: 12px;
          box-shadow: 0 6px 24px rgba(0,0,0,.08); }
        .lt-card button { width: 100%; margin-top: 12px; }
        .lt-error { color: #b3261e; margin: 0 0 8px; }
        #lt-toast { position: fixed; left: 50%; bottom: 20px; transform: translateX(-50%);
          max-width: 90vw; padding: 10px 14px; border-radius: 8px; background: #1b1b1f; color: #fff;
          opacity: 0; transition: opacity .2s; pointer-events: none; }
        #lt-toast[data-show="1"] { opacity: .92; }
        body[data-lt-readonly="1"] #lt-app { opacity: .85; }
        @media (prefers-color-scheme: dark) {
          body { color: #e8e8ea; background: #17171a; }
          input, select, textarea { background: #222226; border-color: #3a3a42; color: inherit; }
          .lt-card { background: #222226; }
        }
        """;

    /// <summary>
    /// 页面运行时：绑定状态、转发事件、收 SSE。
    /// </summary>
    /// <remarks>
    /// 只用原生 API；数据一律走 <c>textContent</c> / <c>value</c>，不拼 HTML。
    /// 事件请求带 CSRF 头，失败只提示不抛；按钮等待期间置 <c>aria-busy</c>，避免连点。
    /// </remarks>
    public const string Runtime = """
        (function () {
          "use strict";
          var base = location.pathname.replace(/\/+$/, "");
          var meta = document.querySelector('meta[name="lt-csrf"]');
          var roleMeta = document.querySelector('meta[name="lt-role"]');
          var csrf = meta ? meta.content : "";
          var role = roleMeta ? roleMeta.content : "operator";
          var state = {};
          var templates = {};
          var busy = false;

          function qsa(sel, root) {
            return Array.prototype.slice.call((root || document).querySelectorAll(sel));
          }

          function isField(el) {
            return el && (el.tagName === "INPUT" || el.tagName === "TEXTAREA" || el.tagName === "SELECT");
          }

          function fieldValue(el) {
            if (el.type === "checkbox") return !!el.checked;
            if (el.type === "number") return el.value === "" ? null : Number(el.value);
            return el.value;
          }

          function setValue(el, v) {
            if (v === null || v === undefined) v = "";
            if (typeof v === "object") v = JSON.stringify(v);
            if (isField(el)) {
              if (el.type === "checkbox") { el.checked = !!v; return; }
              el.value = v;
              return;
            }
            el.textContent = String(v);
          }

          function toast(text) {
            var box = document.getElementById("lt-toast");
            if (!box) return;
            box.textContent = text || "";
            box.setAttribute("data-show", text ? "1" : "0");
            if (text) setTimeout(function () { box.setAttribute("data-show", "0"); }, 4000);
          }

          function apply(next) {
            state = next || {};
            qsa("[data-lt-repeat]").forEach(function (host) {
              var key = host.getAttribute("data-lt-repeat");
              if (!(key in templates)) templates[key] = host.innerHTML;
              var items = state[key];
              if (!Array.isArray(items)) items = [];
              host.innerHTML = "";
              items.forEach(function (item) {
                var box = document.createElement("div");
                box.innerHTML = templates[key];
                var clone = box.firstElementChild;
                if (!clone) return;
                var own = clone.getAttribute("data-lt-bind");
                if (own) setValue(clone, own === "." ? item : state[own]);
                qsa("[data-lt-bind]", clone).forEach(function (el) {
                  var k = el.getAttribute("data-lt-bind");
                  setValue(el, k === "." ? item : state[k]);
                });
                host.appendChild(clone);
              });
            });
            qsa("[data-lt-bind]").forEach(function (el) {
              if (el.closest("[data-lt-repeat]")) return;
              setValue(el, state[el.getAttribute("data-lt-bind")]);
            });
          }

          function collect(el) {
            var values = {};
            var scope = (el && el.closest && el.closest("form")) || document;
            qsa("input[name],textarea[name],select[name]", scope).forEach(function (input) {
              values[input.name] = fieldValue(input);
            });
            return values;
          }

          function send(name, el) {
            if (busy) return;
            busy = true;
            if (el && el.setAttribute) el.setAttribute("aria-busy", "true");
            fetch(base + "/event", {
              method: "POST",
              headers: { "Content-Type": "application/json", "X-LTools-CSRF": csrf },
              body: JSON.stringify({
                event: name,
                values: collect(el),
                control: (el && el.getAttribute && el.getAttribute("name")) || ""
              })
            }).then(function (res) {
              return res.json().catch(function () { return { ok: false, message: "服务返回了看不懂的内容" }; });
            }).then(function (res) {
              if (res && res.data) apply(res.data);
              if (res && res.closed) { closed("应用已关闭"); return; }
              if (!res || !res.ok) toast((res && res.message) || "事件执行失败");
            }).catch(function () {
              toast("连不上 LTools：应用可能已关闭");
            }).then(function () {
              busy = false;
              if (el && el.removeAttribute) el.removeAttribute("aria-busy");
            });
          }

          function closed(text) {
            var app = document.getElementById("lt-app");
            if (app) app.textContent = text;
            toast(text);
          }

          function wire() {
            qsa("[data-lt-event]").forEach(function (el) {
              var name = el.getAttribute("data-lt-event");
              if (!name) return;
              if (el.tagName === "FORM") {
                el.addEventListener("submit", function (e) { e.preventDefault(); send(name, el); });
              } else if (isField(el)) {
                el.addEventListener("change", function () { send(name, el); });
              } else {
                el.addEventListener("click", function (e) {
                  if (el.tagName === "A" && !el.getAttribute("href")) e.preventDefault();
                  send(name, el);
                });
              }
            });
          }

          function connect() {
            if (!window.EventSource) return;
            var es = new EventSource(base + "/events");
            es.addEventListener("data", function (e) {
              try { apply(JSON.parse(e.data)); } catch (_) { /* 忽略坏帧 */ }
            });
            es.addEventListener("closed", function () {
              closed("应用已关闭");
              es.close();
            });
          }

          if (role !== "operator") {
            document.body.setAttribute("data-lt-readonly", "1");
            toast("只读账号：可以看，不能操作");
          } else {
            wire();
          }

          fetch(base + "/state", { headers: { "Accept": "application/json" } })
            .then(function (r) { return r.json(); })
            .then(function (res) {
              if (res && res.ok) apply(res.data);
              else if (res && res.message) toast(res.message);
            })
            .catch(function () { /* 登录过期时刷新会回到登录页 */ })
            .then(connect);
        })();
        """;
}
