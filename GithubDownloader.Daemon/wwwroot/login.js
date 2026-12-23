'use strict';

(() => {
    const form = document.getElementById('loginForm');
    const error = document.getElementById('loginError');
    const button = document.getElementById('loginButton');

    form.addEventListener('submit', async (event) => {
        event.preventDefault();
        error.hidden = true;
        button.disabled = true;
        button.textContent = 'Logging in…';
        try {
            const res = await fetch('/api/auth/login', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({
                    userName: document.getElementById('loginUser').value.trim(),
                    password: document.getElementById('loginPassword').value
                })
            });
            if (res.ok) {
                window.location.replace('/');
                return;
            }
            let message = `Login failed (${res.status})`;
            try {
                const data = await res.json();
                if (data && data.details) message = data.details;
            } catch { /* ignore */ }
            error.textContent = message;
            error.hidden = false;
            document.getElementById('loginPassword').value = '';
            document.getElementById('loginPassword').focus();
        } catch {
            error.textContent = 'The server could not be reached.';
            error.hidden = false;
        } finally {
            button.disabled = false;
            button.textContent = 'Log in';
        }
    });
})();
