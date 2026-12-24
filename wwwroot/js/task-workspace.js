(() => {
    'use strict';
    const workspace = document.querySelector('[data-task-workspace]');
    const message = document.querySelector('[data-workspace-error]');

    document.querySelector('[data-copy-task-link]')?.addEventListener('click', async () => {
        try {
            await navigator.clipboard.writeText(window.location.href);
            if (message) message.textContent = 'Görev bağlantısı kopyalandı.';
        } catch {
            if (message) message.textContent = 'Bağlantı kopyalanamadı. Adres çubuğundaki bağlantıyı kullanabilirsin.';
        }
    });

    workspace?.querySelectorAll('[data-workspace-field]').forEach(form => {
        const input = form.querySelector('[name="value"]');
        const title = form.querySelector('[name="field"]').value === 'title';
        const showValue = value => {
            input.value = value;
            if (input.matches('[data-assignee-select]'))
                input.dispatchEvent(new Event('change', { bubbles: true }));
        };
        form.addEventListener('submit', async event => {
            event.preventDefault();
            const button = form.querySelector('[type="submit"]');
            button.disabled = true;
            if (message) message.textContent = '';
            try {
                const response = await fetch(form.action, { method: 'POST', body: new FormData(form), headers: { Accept: 'application/json' } });
                const result = await response.json();
                if (!response.ok) throw new Error(result.message || 'Değişiklik kaydedilemedi.');
                const savedValue = result.value ?? '';
                showValue(savedValue);
                if (title) {
                    const heading = workspace.querySelector('[data-workspace-heading]');
                    if (heading) heading.textContent = savedValue;
                }
                workspace.querySelectorAll('[data-workspace-version]').forEach(version => { version.value = result.version; });
                if (message) message.textContent = result.message || 'Değişiklik kaydedildi.';
            } catch (error) {
                if (message) message.textContent = error.message || 'Bağlantı kurulamadı. Tekrar deneyin.';
            } finally {
                button.disabled = false;
            }
        });
    });

    document.querySelector('[data-activity-filter]')?.addEventListener('click', event => {
        const button = event.target.closest('[data-filter]');
        if (!button) return;
        document.querySelectorAll('[data-activity-filter] [data-filter]').forEach(item => item.setAttribute('aria-pressed', String(item === button)));
        document.querySelectorAll('[data-activity-kind]').forEach(item => { item.hidden = button.dataset.filter !== 'all' && item.dataset.activityKind !== button.dataset.filter; });
    });

    document.querySelectorAll('[data-mention-picker]').forEach(picker => {
        const search = picker.querySelector('[data-mention-search]');
        const textarea = picker.closest('form').querySelector('textarea[name="body"]');
        search.addEventListener('input', () => {
            const term = search.value.trim().toLocaleLowerCase('tr');
            picker.querySelectorAll('[data-mention-name]').forEach(item => { item.closest('label').hidden = !item.dataset.mentionName.toLocaleLowerCase('tr').includes(term); });
        });
        picker.addEventListener('change', event => {
            const item = event.target.closest('[data-mention-name]');
            if (!item || !item.checked) return;
            const mention = '@' + item.dataset.mentionName;
            if (!textarea.value.includes(mention)) textarea.value += (textarea.value ? ' ' : '') + mention + ' ';
            textarea.focus();
        });
    });

    const drop = document.querySelector('[data-attachment-drop]');
    if (drop) {
        const input = drop.querySelector('input[type="file"]');
        ['dragenter', 'dragover'].forEach(type => drop.addEventListener(type, event => { event.preventDefault(); drop.classList.add('is-dragging'); }));
        ['dragleave', 'drop'].forEach(type => drop.addEventListener(type, event => { event.preventDefault(); drop.classList.remove('is-dragging'); }));
        drop.addEventListener('drop', event => { if (event.dataTransfer.files.length) input.files = event.dataTransfer.files; });
    }

    function setupProjectPicker(container) {
        container.querySelectorAll('[data-project-picker]').forEach(picker => {
            if (picker.dataset.initialized) return;
            picker.dataset.initialized = 'true';
            const select = picker.querySelector('[data-project-select]');
            const search = picker.querySelector('[data-project-search]');
            const selected = picker.querySelector('[data-project-selected]');
            search.hidden = false;
            const update = () => {
                const option = select.selectedOptions[0];
                selected.lastElementChild.textContent = option?.textContent || '';
                selected.style.setProperty('--project-color', option?.dataset.color || '#7864D9');
                const icon = option?.dataset.icon || 'folder';
                selected.querySelector('use').setAttribute('href', '#pen-' + icon);
                const fullForm = picker.closest('form')?.querySelector('[data-quick-full-form]');
                if (fullForm) {
                    const url = new URL(fullForm.href);
                    if (select.value) url.searchParams.set('projectId', select.value);
                    else url.searchParams.delete('projectId');
                    fullForm.href = url.toString();
                }
            };
            search.addEventListener('input', () => {
                const term = search.value.trim().toLocaleLowerCase('tr');
                Array.from(select.options).forEach(option => { option.hidden = Boolean(option.value) && !(option.dataset.search || option.textContent).toLocaleLowerCase('tr').includes(term); });
            });
            select.addEventListener('change', update);
            update();
        });
    }
    setupProjectPicker(document);

    document.addEventListener('change', event => {
        const select = event.target.closest('[data-kind-select]');
        if (!select) return;
        const icons = {
            '0': ['Task', 'clipboard'], '1': ['Bug', 'alert'],
            '2': ['Feature', 'layers'], '3': ['Improvement', 'lightbulb']
        };
        const [kind, icon] = icons[select.value] || icons['0'];
        const badge = select.closest('[data-kind-field]').querySelector('.pen-kind');
        badge.className = 'pen-kind kind-' + kind;
        badge.querySelector('use').setAttribute('href', '#pen-' + icon);
    });

    const dialog = document.querySelector('[data-quick-dialog]');
    const holder = dialog?.querySelector('[data-quick-content]');
    let origin = null;
    const showError = (form, text) => { const error = form.querySelector('[data-quick-error]'); if (error) error.textContent = text; };
    async function openQuick(link) {
        origin = link;
        const response = await fetch(link.dataset.quickUrl);
        if (!response.ok) throw new Error('Form yüklenemedi.');
        holder.innerHTML = await response.text();
        setupProjectPicker(holder);
        if (window.WorkFlowInitAssignees) window.WorkFlowInitAssignees(holder);
        dialog.showModal();
        holder.querySelector('input[name="Title"]')?.focus();
    }
    document.querySelectorAll('[data-quick-create]').forEach(link => link.addEventListener('click', event => {
        if (!dialog?.showModal) return;
        event.preventDefault();
        openQuick(link).catch(() => { window.location.href = link.href; });
    }));
    dialog?.addEventListener('click', event => { if (event.target.closest('[data-close-quick]')) dialog.close(); });
    dialog?.addEventListener('close', () => origin?.focus());
    dialog?.addEventListener('submit', async event => {
        const form = event.target.closest('[data-quick-create-form]');
        if (!form) return;
        event.preventDefault();
        const button = form.querySelector('[type="submit"]');
        button.disabled = true;
        try {
            const response = await fetch(form.action, { method: 'POST', body: new FormData(form), headers: { Accept: 'application/json' } });
            if (response.status === 422) {
                holder.innerHTML = await response.text();
                setupProjectPicker(holder);
                if (window.WorkFlowInitAssignees) window.WorkFlowInitAssignees(holder);
                holder.querySelector('[role="alert"]')?.focus();
                return;
            }
            if (!response.ok) throw new Error('Görev kaydedilemedi. Tekrar deneyin.');
            const result = await response.json();
            window.location.assign(result.redirectUrl);
        } catch (error) {
            showError(form, error.message || 'Bağlantı kurulamadı.');
        } finally { button.disabled = false; }
    });
})();
