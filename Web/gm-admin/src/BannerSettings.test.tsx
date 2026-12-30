import { fireEvent, screen, waitFor } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import { api, ApiError } from './api';
import { renderApp } from './test-utils';

vi.mock('./api', async original => ({ ...await original<typeof import('./api')>(), api: vi.fn() }));
const mocked = vi.mocked(api);
const control = (name: string) => screen.getByRole('switch', { name }) as HTMLButtonElement;

beforeEach(() => {
  const settings = { enabled: true, revision: 5, items: [
    { key: 'cow-paradise', name: '牛头怪乐园', group: 'event', condition: '开放中', enabled: false },
    { key: 'premium-22', name: '霸王之契约', group: 'premium', condition: '契约有效期内', enabled: true }
  ] };
  mocked.mockImplementation(async (path, payload) => {
    if (path === 'auth/status') return { initialized: true };
    if (path === 'auth/session') return { id: 1, loginName: '管理员', permissions: ['QueryPlayers', 'SendMail', 'GrantCera', 'ViewAudit'], expiresAt: '2030-01-01T00:00:00Z' };
    if (path !== 'banner-settings') return undefined;
    if (payload) {
      const { key, enabled } = payload as { key: string; enabled: boolean };
      if (key === 'master') settings.enabled = enabled;
      else settings.items.find(item => item.key === key)!.enabled = enabled;
      settings.revision++;
    }
    return structuredClone(settings);
  });
});

it('单项通知明确说明开关只影响横幅', async () => {
  renderApp('/banner-settings');
  await screen.findByText('牛头怪乐园');
  fireEvent.click(control('牛头怪乐园'));
  await screen.findByText('牛头怪乐园横幅已开启');
  fireEvent.click(control('霸王之契约'));
  await screen.findByText('霸王之契约横幅已关闭');
});

it('关闭总开关保留单项，重新开启使用最新版本', async () => {
  renderApp('/banner-settings');
  await screen.findByText('牛头怪乐园');
  fireEvent.click(control('横幅总开关'));
  await screen.findByText('横幅总开关已关闭');
  await waitFor(() => expect(control('横幅总开关').getAttribute('aria-checked')).toBe('false'));
  expect(control('霸王之契约').disabled).toBe(true);
  expect(control('霸王之契约').getAttribute('aria-checked')).toBe('true');
  fireEvent.click(control('横幅总开关'));
  await waitFor(() => expect(control('牛头怪乐园').disabled).toBe(false));
  expect(mocked).toHaveBeenCalledWith('banner-settings', { key: 'master', enabled: true, revision: 6 });
  expect(control('牛头怪乐园').getAttribute('aria-checked')).toBe('false');
});

it('筛选显示类别，版本冲突保留原值并锁定至重新读取', async () => {
  renderApp('/banner-settings');
  await screen.findByText('牛头怪乐园');
  fireEvent.click(screen.getAllByText('活动')[0]);
  expect(screen.queryByText('霸王之契约')).toBeNull();
  mocked.mockRejectedValueOnce(new ApiError(409, '版本冲突'));
  fireEvent.click(control('牛头怪乐园'));
  await screen.findByText('请先重新读取生效横幅设置');
  expect(control('牛头怪乐园').disabled).toBe(true);
  expect(control('牛头怪乐园').getAttribute('aria-checked')).toBe('false');
  fireEvent.click(screen.getAllByRole('button', { name: '重新读取' })[0]);
  await waitFor(() => expect(control('牛头怪乐园').disabled).toBe(false));
});
