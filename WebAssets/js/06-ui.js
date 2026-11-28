/* =====================================================================
   StarLaunch · 通用 UI：Toast、浮层、快捷键
   ---------------------------------------------------------------------
   跨页面共用的小交互，和具体业务无关。
   ===================================================================== */
(function (global) {
    'use strict';

    const SL = global.SL;

    const { $, escapeHtml } = SL.core;
    const { QUOTES } = SL.data;
    const homeMod = SL.core.mod('home');
    const renderInstanceOptions = (...args) => homeMod.renderInstanceOptions(...args);
    const launchMod = SL.core.mod('launch');
    const closeLaunch = (...args) => launchMod.closeLaunch(...args);

    let quoteIndex = 0;

    /* -----------------------------------------------------------------
       Toast
       ----------------------------------------------------------------- */
    function toast(message, icon) {
        const host = $('#toasts');
        if (!host) return;
        const el = document.createElement('div');
        el.className = 'toast';
        el.innerHTML = '<svg class="icon" aria-hidden="true"><use href="#' + (icon || 'i-check') + '"/></svg><span>' + escapeHtml(message) + '</span>';
        host.appendChild(el);
        requestAnimationFrame(() => el.classList.add('is-in'));
        while (host.children.length > 3) host.firstElementChild.remove();
        window.setTimeout(() => {
            el.classList.remove('is-in');
            window.setTimeout(() => el.remove(), 220);
        }, 2600);
    }


    /* -----------------------------------------------------------------
       确认弹窗
       -----------------------------------------------------------------
       和 Custom.xaml 里的 MyDialog 一样，确认框是网页自己画的浮层，
       宿主不再弹系统 MessageBox：这样按钮、圆角、配色、动画全走同一套
       材质，也会跟着网页缩放和深浅色模式走。

       约定：危险操作把焦点放在「取消」上，回车不会误删东西；
       Esc 和点遮罩都算取消。
       ----------------------------------------------------------------- */
    let dialogSeq = 0;

    /**
     * 打开确认弹窗，返回 Promise<boolean>（确定 true / 取消 false）。
     *   dialog({ title, message, danger, okLabel, cancelLabel })
     * message 里的 \n 原样保留（CSS 用 white-space: pre-wrap）。
     */
    function dialog(options) {
        const opts = options || {};
        const title = String(opts.title || 'StarLaunch');
        const message = String(opts.message || '确定要继续吗？');
        const danger = opts.danger === true;
        const okLabel = String(opts.okLabel || '确定');
        // cancelLabel 显式传 null：只要一个「知道了」的纯提示框（宿主报错就是这样用的）
        const cancelLabel = opts.cancelLabel === null ? null : String(opts.cancelLabel || '取消');

        closePopovers(); // 弹窗盖住页面时，先把菜单 / 浮层收掉

        return new Promise((resolve) => {
            const titleId = 'dialogTitle' + (++dialogSeq);
            const previousFocus = document.activeElement;

            const modal = document.createElement('div');
            modal.className = 'modal confirm-modal';

            const scrim = document.createElement('div');
            scrim.className = 'modal-scrim';

            const card = document.createElement('div');
            card.className = 'modal-card confirm-card';
            card.setAttribute('role', 'dialog');
            card.setAttribute('aria-modal', 'true');
            card.setAttribute('aria-labelledby', titleId);

            const head = document.createElement('div');
            head.className = 'confirm-head';

            const mark = document.createElement('span');
            mark.className = 'confirm-mark' + (danger ? ' is-danger' : '');
            mark.innerHTML = '<svg class="icon" aria-hidden="true"><use href="#i-info"/></svg>';

            const copy = document.createElement('div');
            copy.className = 'confirm-copy';
            const heading = document.createElement('h2');
            heading.id = titleId;
            heading.textContent = title;
            copy.appendChild(heading);

            head.appendChild(mark);
            head.appendChild(copy);

            const body = document.createElement('p');
            body.className = 'confirm-body';
            body.textContent = message;

            const actions = document.createElement('div');
            actions.className = 'confirm-actions';

            const cancelBtn = document.createElement('button');
            cancelBtn.type = 'button';
            cancelBtn.className = 'btn btn-ghost';
            cancelBtn.textContent = cancelLabel;

            const okBtn = document.createElement('button');
            okBtn.type = 'button';
            okBtn.className = 'btn ' + (danger ? 'btn-danger' : 'btn-filled');
            okBtn.textContent = okLabel;

            if (cancelLabel !== null) actions.appendChild(cancelBtn);
            actions.appendChild(okBtn);

            card.appendChild(head);
            card.appendChild(body);
            card.appendChild(actions);
            modal.appendChild(scrim);
            modal.appendChild(card);

            let settled = false;
            const finish = (ok) => {
                if (settled) return;
                settled = true;
                modal.classList.add('is-out');
                window.setTimeout(() => modal.remove(), 160);
                // 关掉后把焦点还回原处，键盘操作不丢位置
                if (previousFocus && previousFocus !== document.body &&
                    document.contains(previousFocus)) {
                    try { previousFocus.focus({ preventScroll: true }); } catch (err) { /* 元素已不可聚焦 */ }
                }
                resolve(ok);
            };

            scrim.addEventListener('click', () => finish(false));
            cancelBtn.addEventListener('click', () => finish(false));
            okBtn.addEventListener('click', () => finish(true));

            // 键盘只作用在弹窗内：Esc 取消，Tab 在两个按钮之间循环
            card.addEventListener('keydown', (event) => {
                if (event.key === 'Escape') {
                    event.preventDefault();
                    event.stopPropagation();
                    finish(false);
                    return;
                }
                if (event.key !== 'Tab') return;
                const buttons = cancelLabel === null ? [okBtn] : [cancelBtn, okBtn];
                const index = buttons.indexOf(document.activeElement);
                event.preventDefault();
                const next = event.shiftKey
                    ? buttons[index <= 0 ? buttons.length - 1 : index - 1]
                    : buttons[(index + 1) % buttons.length];
                next.focus({ preventScroll: true });
            });

            document.body.appendChild(modal);
            (danger && cancelLabel !== null ? cancelBtn : okBtn).focus({ preventScroll: true });
        });
    }


    /* -----------------------------------------------------------------
       浮层
       ----------------------------------------------------------------- */
    function closePopovers() {
        const instPop = $('#instPop');
        const instTrigger = $('#instPicker');
        if (instPop) instPop.hidden = true;
        if (instTrigger) instTrigger.setAttribute('aria-expanded', 'false');
        const slab = $('.slab--launch');
        if (slab) slab.classList.remove('is-expanded');
        const accountPop = $('#accountPop');
        const accountTrigger = $('#railAvatar');
        if (accountPop) accountPop.hidden = true;
        if (accountTrigger) accountTrigger.setAttribute('aria-expanded', 'false');
    }

    function positionAccountPop() {
        const pop = $('#accountPop');
        const trigger = $('#railAvatar');
        if (!pop || !trigger) return;
        const rect = trigger.getBoundingClientRect();
        const width = pop.offsetWidth || 288;
        const left = Math.min(window.innerWidth - width - 14, rect.right + 12);
        pop.style.left = Math.max(14, left) + 'px';
        pop.style.bottom = Math.max(14, window.innerHeight - rect.bottom - 6) + 'px';
        pop.style.top = 'auto';
    }

    function toggleInstancePicker() {
        const pop = $('#instPop');
        const trigger = $('#instPicker');
        const slab = $('.slab--launch');
        if (!pop || !trigger) return;
        const willOpen = pop.hidden;
        if (willOpen) {
            renderInstanceOptions();
            const accountPop = $('#accountPop');
            if (accountPop) accountPop.hidden = true;
        }
        pop.hidden = !willOpen;
        trigger.setAttribute('aria-expanded', String(willOpen));
        if (slab) slab.classList.toggle('is-expanded', willOpen);
    }

    function toggleAccountPopover() {
        const pop = $('#accountPop');
        const trigger = $('#railAvatar');
        if (!pop || !trigger) return;
        const willOpen = pop.hidden;
        if (willOpen) {
            const instPop = $('#instPop');
            if (instPop) instPop.hidden = true;
        }
        pop.hidden = !willOpen;
        trigger.setAttribute('aria-expanded', String(willOpen));
        if (willOpen) positionAccountPop();
    }


    /* 事件绑定 */
    function bindPopovers() {
        /* 实例选择器 */
        const instPicker = $('#instPicker');
        if (instPicker) {
            instPicker.addEventListener('click', (event) => {
                event.stopPropagation();
                toggleInstancePicker();
            });
    }

    /* 账户浮层 */
    const railAvatar = $('#railAvatar');
    if (railAvatar) {
        railAvatar.addEventListener('click', (event) => {
            event.stopPropagation();
            toggleAccountPopover();
        });
    }
    const accountPop = $('#accountPop');
    if (accountPop) {
        accountPop.addEventListener('click', (event) => {
            if (event.target.closest('.pop-item, .link')) closePopovers();
        });
    }

    }

    /* 事件绑定 */
    function bindQuote() {
        /* 换一句 */
        const quoteBtn = $('#quoteBtn');
        if (quoteBtn) {
            quoteBtn.addEventListener('click', () => {
                quoteIndex = (quoteIndex + 1) % QUOTES.length;
                const el = $('#heroQuote');
                if (el) el.textContent = QUOTES[quoteIndex];
                quoteBtn.classList.remove('is-spin');
                void quoteBtn.offsetWidth;
                quoteBtn.classList.add('is-spin');
            });
    }

    }

    /* 事件绑定 */
    function bindIdle() {
        const root = document.documentElement;

        /* 10 秒没有输入就把装饰动画停掉。
           氛围光一直在缓慢漂移，导航栏 / 提示浮层的 backdrop-filter 就得跟着
           每帧重新采样背景，这是整台机器上最常驻的一笔合成开销（笔记本尤其明显）。
           动画本身 46 秒才走完一圈，停住基本看不出来；鼠标一动立刻恢复。 */
        const IDLE_MS = 10000;
        let idleTimer = 0;
        let lastArm = 0;

        const sleep = () => {
            idleTimer = 0;
            if (!document.hidden) root.classList.add('is-idle');
        };

        const arm = () => {
            global.clearTimeout(idleTimer);
            idleTimer = global.setTimeout(sleep, IDLE_MS);
        };

        const wake = () => {
            const now = Date.now();
            // 指针一直在动的时候别每个事件都 clearTimeout/setTimeout 一次
            if (!root.classList.contains('is-idle') && now - lastArm < 1200) return;
            lastArm = now;
            root.classList.remove('is-idle');
            arm();
        };

        /* 后台时暂停装饰动画（隐藏时 JS 定时器也会被节流，这里直接挂上） */
        document.addEventListener('visibilitychange', () => {
            if (document.hidden) {
                global.clearTimeout(idleTimer);
                idleTimer = 0;
                root.classList.add('is-idle');
            } else {
                wake();
            }
        });

        ['pointerdown', 'pointermove', 'keydown', 'wheel', 'focus', 'scroll'].forEach((type) => {
            global.addEventListener(type, wake, { passive: true, capture: true });
        });
        wake();
    }

    /* 事件绑定 */
    function bindKeyboard() {
        /* 键盘 */
        document.addEventListener('keydown', (event) => {
            // 屏蔽打开控制台 / 查看源代码的快捷键。
            // 宿主已经关掉 DevTools，这里再兜一层，避免焦点在网页上时被浏览器绕过。
            const key = (event.key || '').toLowerCase();
            if (event.key === 'F12' ||
                (event.ctrlKey && event.shiftKey && ['i', 'j', 'c', 'k'].indexOf(key) !== -1) ||
                (event.ctrlKey && !event.shiftKey && !event.altKey && key === 'u')) {
                event.preventDefault();
                event.stopPropagation();
                return;
            }

            if (event.key !== 'Escape') return;
            // 启动已经不开弹窗了：准备阶段按 Esc 等于「算了，取消这次启动」
            const launchState = $('#launchState');
            if (launchState && !launchState.hidden) {
                closeLaunch();
                return;
            }
            closePopovers();
        });

        /* Ctrl+Shift+M：极简模式开关。和标题栏按钮、设置页开关同一个入口，
           不用先去设置页翻。输入框里也照常生效（它不改内容，只是换布局）。 */
        document.addEventListener('keydown', (event) => {
            if (!event.ctrlKey || !event.shiftKey || event.altKey) return;
            if ((event.key || '').toLowerCase() !== 'm') return;
            event.preventDefault();
            const settingsMod = SL.core.mod('settings');
            if (typeof settingsMod.toggleMinimal === 'function') settingsMod.toggleMinimal();
        });
    }

    /* -----------------------------------------------------------------
       侧边栏选中指示块
       -----------------------------------------------------------------
       整个导航只有一块高亮（.rail-glide），换页时在两项之间滑动。
       这里只负责量当前项的盒子，写进 --glide-y / --glide-h；
       位移交给 CSS 的 transform 过渡，不碰 layout。 */
    function syncRailGlide() {
        const rail = $('.rail');
        const active = $('.rail-item.is-active');
        if (!rail || !active) return;
        const railBox = rail.getBoundingClientRect();
        const itemBox = active.getBoundingClientRect();
        const first = !rail.classList.contains('is-glide-ready');
        rail.style.setProperty('--glide-y', (itemBox.top - railBox.top) + 'px');
        rail.style.setProperty('--glide-h', itemBox.height + 'px');
        if (first) rail.classList.add('is-glide-snap');
        rail.classList.add('is-glide-ready');
        if (first) {
            // 让第一帧带着最终位置画完，再把过渡还回去
            global.requestAnimationFrame(() => {
                global.requestAnimationFrame(() => rail.classList.remove('is-glide-snap'));
            });
        }
    }

    /* -----------------------------------------------------------------
       主视觉视差
       -----------------------------------------------------------------
       鼠标在右侧主视觉上移动时，前景吉祥物比背景光斑多走一点。
       只写 --px / --py 两个数字，实际位移由 CSS 的 translate 完成；
       pointermove 用 rAF 合并，避免每个事件都写一次样式。 */
    function bindHeroParallax() {
        const art = $('.hero-art');
        if (!art || !global.matchMedia) return;
        if (!global.matchMedia('(hover: hover) and (pointer: fine)').matches) return;
        if (global.matchMedia('(prefers-reduced-motion: reduce)').matches) return;

        let frame = 0;
        let px = 0;
        let py = 0;
        let box = null;

        /* 主视觉的盒模型只在指针进出的那一下量一次：
           pointermove 里读 getBoundingClientRect 会和上一帧刚写的 --px/--py
           挤在同一帧里，每次移动都强制一次同步布局（高刷鼠标尤其明显）。 */
        const measure = () => { box = art.getBoundingClientRect(); };

        const paint = () => {
            frame = 0;
            art.style.setProperty('--px', px.toFixed(3));
            art.style.setProperty('--py', py.toFixed(3));
        };

        const move = (event) => {
            if (!box || !box.width || !box.height) {
                measure();
                if (!box || !box.width || !box.height) return;
            }
            px = Math.max(-1, Math.min(1, ((event.clientX - box.left) / box.width) * 2 - 1));
            py = Math.max(-1, Math.min(1, ((event.clientY - box.top) / box.height) * 2 - 1));
            if (!frame) frame = global.requestAnimationFrame(paint);
        };

        const rest = () => {
            px = 0;
            py = 0;
            box = null;
            if (!frame) frame = global.requestAnimationFrame(paint);
        };

        global.addEventListener('resize', () => { box = null; });
        art.addEventListener('pointerenter', measure);
        art.addEventListener('pointermove', move);
        art.addEventListener('pointerleave', rest);
    }

    /** 窗口尺寸变化后，浮层要跟着挪位置 */
    function repositionPopovers() {
        const pop = $('#accountPop');
        if (pop && !pop.hidden) positionAccountPop();
    }

    SL.ui = Object.assign(SL.ui || {}, { syncRailGlide, repositionPopovers, toast, dialog, closePopovers, positionAccountPop, toggleInstancePicker, toggleAccountPopover, bindPopovers, bindQuote, bindHeroParallax, bindIdle, bindKeyboard });
})(window);
