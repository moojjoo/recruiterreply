'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const ts = require('typescript');

function render(component, { cookie = true, rejectStart = false } = {}) {
  const events = [], starts = [], toasts = [];
  const window = { location: { href: '/initial' } };
  const react = {
    createElement: (type, props, ...children) => ({ type, props: props || {}, children }),
    useState: (initial) => [initial, () => {}],
    useEffect: () => {},
  };
  const start = async (kind, provider) => {
    starts.push([kind, provider]);
    if (rejectStart) throw new Error('Synthetic unavailable');
    return { data: { authorizationUrl: '/synthetic-hosted', redirectUrl: '/synthetic-google' } };
  };
  const deps = {
    react,
    'react-router-dom': { useSearchParams: () => [new URLSearchParams()] },
    '../../hooks/useAuth': { useAuth: () => ({ login: async () => {}, register: async () => {} }) },
    '../../hooks/useToast': { useToast: () => ({ showToast: (...args) => toasts.push(args) }) },
    '../../services/authMode': { isCookieAuthEnabled: () => cookie },
    '../../services/api/authService': { authService: {
      cognitoLoginStart: (provider) => start('cognito', provider),
      googleLoginStart: () => start('google'),
    } },
    '../../utils/productAnalytics': { trackProductEvent: (...args) => events.push(args) },
    '../common/Input': { Input: 'Input' },
    '../common/Button': { Button: 'Button' },
    '../common/Card': { Card: 'Card' },
  };
  const source = fs.readFileSync(path.join(__dirname, component + '.tsx'), 'utf8');
  const output = ts.transpileModule(source, { compilerOptions: {
    module: ts.ModuleKind.CommonJS, jsx: ts.JsxEmit.React, esModuleInterop: true,
    target: ts.ScriptTarget.ES2022,
  } }).outputText;
  const exports = {};
  vm.runInNewContext(output, { exports, window, require: (id) => {
    assert.ok(Object.hasOwn(deps, id), 'Unexpected dependency: ' + id);
    return deps[id];
  } });
  return { tree: exports[component](), events, starts, toasts, window };
}

function find(node, predicate) {
  if (!node || typeof node !== 'object') return undefined;
  if (predicate(node)) return node;
  for (const child of node.children || []) {
    const match = find(child, predicate);
    if (match) return match;
  }
}
function button(tree, label) {
  const found = find(tree, n => n.type === 'Button' && n.children.includes(label));
  assert.ok(found, 'Missing button ' + label);
  return found;
}

for (const component of ['LoginForm', 'RegisterForm']) {
  for (const label of ['Continue with Google', 'Continue with email']) {
    test(component + ': hosted ' + label + ' starts auth without claiming completion', async () => {
      const state = render(component);
      await button(state.tree, label).props.onClick();
      assert.equal(state.starts.length, 1);
      assert.equal(state.starts[0][0], 'cognito');
      assert.equal(state.starts[0][1], label.endsWith('Google') ? 'Google' : undefined);
      assert.equal(state.window.location.href, '/synthetic-hosted');
      assert.deepEqual(state.events, []);
    });
    test(component + ': failed hosted ' + label + ' emits no completion', async () => {
      const state = render(component, { rejectStart: true });
      await button(state.tree, label).props.onClick();
      assert.equal(state.window.location.href, '/initial');
      assert.equal(state.toasts.length, 1);
      assert.deepEqual(state.events, []);
    });
  }
  test(component + ': legacy Google start is not completed authentication', async () => {
    const state = render(component, { cookie: false });
    await button(state.tree, 'Continue with Google').props.onClick();
    assert.equal(state.starts[0][0], 'google');
    assert.equal(state.window.location.href, '/synthetic-google');
    assert.deepEqual(state.events, []);
  });
  test(component + ': successful password flow keeps its completion event', async () => {
    const state = render(component, { cookie: false });
    const form = find(state.tree, n => n.type === 'form');
    assert.ok(form);
    await form.props.onSubmit({ preventDefault() {} });
    assert.equal(state.events.length, 1);
    assert.equal(state.events[0][0], component === 'LoginForm' ? 'login' : 'sign_up');
    assert.equal(state.events[0][1].method, 'password');
    assert.equal(state.window.location.href, '/dashboard');
  });
}
