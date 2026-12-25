import { render, screen } from '@testing-library/react';
import { theme } from 'antd';
import { afterEach, expect, it, vi } from 'vitest';
import { LookProvider } from './look';

function Motion() { return <span>{`motion:${theme.useToken().token.motion}`}</span>; }
afterEach(() => { vi.restoreAllMocks(); });

// jsdom runs no animations; what can be held here is that the stylesheet's switch and antd's switch move together.
it.each([[true, 'motion:false'], [false, 'motion:true']])('减少动态效果为 %s 时，antd 动画开关与样式标记保持一致', async (reduced, text) => {
  const original = window.matchMedia('');
  vi.spyOn(window, 'matchMedia').mockImplementation(query => ({ ...original, matches: reduced && query === '(prefers-reduced-motion: reduce)' }));
  render(<LookProvider><Motion /></LookProvider>);
  expect(await screen.findByText(text)).toBeTruthy();
  expect(document.documentElement.hasAttribute('data-reduced-motion')).toBe(reduced);
});
