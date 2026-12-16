(function () {
    'use strict';

    var submitting = false;
    var timerId = null;

    function formatElapsed(sec) {
        var m = Math.floor(sec / 60);
        var s = sec % 60;
        return (m < 10 ? '0' : '') + m + ':' + (s < 10 ? '0' : '') + s;
    }

    function ensureOverlay() {
        var existing = document.getElementById('ai-wait-overlay');
        if (existing) return existing;

        var overlay = document.createElement('div');
        overlay.id = 'ai-wait-overlay';
        overlay.className = 'ai-wait-overlay';
        overlay.setAttribute('role', 'status');
        overlay.setAttribute('aria-live', 'polite');
        overlay.setAttribute('aria-modal', 'true');
        overlay.hidden = true;

        var card = document.createElement('div');
        card.className = 'ai-wait-card';

        var spinner = document.createElement('div');
        spinner.className = 'ai-spinner';
        spinner.setAttribute('aria-hidden', 'true');

        var title = document.createElement('h3');
        title.id = 'ai-wait-title';
        title.textContent = 'DGX AI 正在分析流程圖與需求';

        var desc = document.createElement('p');
        desc.id = 'ai-wait-desc';
        desc.className = 'ai-wait-desc';
        desc.textContent = '正在處理，完成後將顯示分析結果';

        var meta = document.createElement('p');
        meta.id = 'ai-wait-meta';
        meta.className = 'ai-wait-meta';
        meta.textContent = '已等待 00:00 · 系統已保護表單內容，請勿重複點擊或關閉分頁';

        card.appendChild(spinner);
        card.appendChild(title);
        card.appendChild(desc);
        card.appendChild(meta);
        overlay.appendChild(card);
        document.body.appendChild(overlay);
        return overlay;
    }

    function showOverlay(customTitle, customDesc) {
        var overlay = ensureOverlay();
        var titleEl = document.getElementById('ai-wait-title');
        var descEl = document.getElementById('ai-wait-desc');
        var metaEl = document.getElementById('ai-wait-meta');
        if (titleEl) titleEl.textContent = customTitle || 'DGX AI 正在分析流程圖與需求';
        if (descEl) descEl.textContent = customDesc || '正在處理，完成後將顯示分析結果';

        var startedAt = Date.now();
        if (timerId !== null) {
            window.clearInterval(timerId);
            timerId = null;
        }
        function tick() {
            var elapsed = Math.max(0, Math.floor((Date.now() - startedAt) / 1000));
            if (metaEl) {
                metaEl.textContent = '已等待 ' + formatElapsed(elapsed) + ' · 系統已保護表單內容，請勿重複點擊或關閉分頁';
            }
        }
        tick();
        timerId = window.setInterval(tick, 1000);

        overlay.hidden = false;
        document.body.setAttribute('aria-busy', 'true');
    }

    function resetState() {
        submitting = false;
        if (timerId !== null) {
            window.clearInterval(timerId);
            timerId = null;
        }
        var overlay = document.getElementById('ai-wait-overlay');
        if (overlay) overlay.hidden = true;
        document.body.removeAttribute('aria-busy');

        var disabledBtns = document.querySelectorAll('button[data-ai-locked="true"]');
        for (var i = 0; i < disabledBtns.length; i++) {
            disabledBtns[i].disabled = false;
            disabledBtns[i].removeAttribute('data-ai-locked');
        }
    }

    function shouldTriggerWait(form, submitter) {
        if (submitter && submitter.getAttribute('data-ai-skip') === 'true') {
            return false;
        }
        if (submitter && submitter.getAttribute('data-ai-submit') === 'true') {
            return true;
        }
        return form && form.getAttribute('data-ai-loading') === 'true';
    }

    document.addEventListener('submit', function (event) {
        var form = event.target;
        if (!form || form.tagName !== 'FORM') return;
        var submitter = event.submitter || null;
        var actionAttr = (form.getAttribute('action') || '');
        var isWorkAction = actionAttr.indexOf('/work-actions/') === 0;

        if (submitting) {
            event.preventDefault();
            return;
        }

        if (!shouldTriggerWait(form, submitter)) {
            if (isWorkAction) {
                submitting = true;
                window.setTimeout(function () {
                    var buttons = document.querySelectorAll('button[type="submit"], button:not([type])');
                    for (var i = 0; i < buttons.length; i++) {
                        var btn = buttons[i];
                        if (!btn.disabled) {
                            btn.disabled = true;
                            btn.setAttribute('data-ai-locked', 'true');
                        }
                    }
                }, 0);
            }
            return;
        }

        submitting = true;

        var customTitle = (submitter && submitter.getAttribute('data-ai-title'))
            || form.getAttribute('data-ai-title')
            || 'DGX AI 正在分析流程圖與需求';
        var customDesc = (submitter && submitter.getAttribute('data-ai-desc'))
            || form.getAttribute('data-ai-desc')
            || '正在處理，完成後將顯示分析結果';

        showOverlay(customTitle, customDesc);

        // Lock all AI submit buttons asynchronously so the browser still includes the submitter's name/value in POST body.
        window.setTimeout(function () {
            var buttons = document.querySelectorAll('button[type="submit"], button:not([type])');
            for (var i = 0; i < buttons.length; i++) {
                var btn = buttons[i];
                if (!btn.disabled) {
                    btn.disabled = true;
                    btn.setAttribute('data-ai-locked', 'true');
                }
            }
        }, 0);
    }, true);


    document.addEventListener('click', function (event) {
        var btn = event.target && event.target.closest ? event.target.closest('[data-copy-target]') : null;
        if (!btn) return;
        var sel = btn.getAttribute('data-copy-target');
        if (!sel) return;
        var target = document.querySelector(sel);
        if (!target) return;
        var text = ('value' in target) ? target.value : (target.textContent || '');
        if (!text) return;
        var origLabel = btn.getAttribute('data-copy-orig') || btn.textContent;
        btn.setAttribute('data-copy-orig', origLabel);
        function showCopied() {
            btn.textContent = '✓ 已複製完整開發規格與 AI 指令';
            window.setTimeout(function () { btn.textContent = origLabel; }, 2500);
        }
        if (navigator.clipboard && navigator.clipboard.writeText) {
            navigator.clipboard.writeText(text).then(showCopied).catch(function () {
                fallbackCopy(text, showCopied);
            });
        } else {
            fallbackCopy(text, showCopied);
        }
    });

    function fallbackCopy(text, onDone) {
        var ta = document.createElement('textarea');
        ta.value = text;
        ta.setAttribute('readonly', '');
        ta.style.position = 'fixed';
        ta.style.left = '-9999px';
        document.body.appendChild(ta);
        ta.select();
        try { document.execCommand('copy'); if (onDone) onDone(); } finally { document.body.removeChild(ta); }
    }

    window.addEventListener('pageshow', function (event) {
        if (event && event.persisted) {
            window.location.reload();
            return;
        }
        resetState();
    });
})();
