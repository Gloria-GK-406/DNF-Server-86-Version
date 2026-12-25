import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, ApiError } from './api';
import type { PlayerItemRule, PlayerPortalSettings } from './playerApi';
import { renderApp } from './test-utils';
vi.mock('./api', async original => ({ ...await original<typeof import('./api')>(), api: vi.fn() }));
const mocked = vi.mocked(api);
/** What the catalog service answers: `groupKey` on an item's details and `groupItemIds` on a search row come from its one judgement. */
type Item = { name: string; jobs?: string[]; groupKey: string };
const ticket: Item = { name: '辅助装备任务完成券', groupKey: 'ticket' };
let items: Record<number, Item>;
let settings: PlayerPortalSettings;
const entry = (id: number) => ({ itemId: id, name: items[id].name, category: 'other', equipmentType: null, level: 1, rarity: 1, ...(items[id].jobs && { jobs: items[id].jobs }) });
function searchRows() {
  const groups = new Map<string, number[]>();
  for (const id of Object.keys(items).map(Number)) groups.set(items[id].groupKey, [...groups.get(items[id].groupKey) ?? [], id]);
  return [...groups.values()].map(ids => ({ ...entry(ids[0]), groupItemIds: ids }));
}
beforeEach(() => {
  items = { 3: ticket, 4: ticket, 5: ticket, 9: { name: '其他物品', groupKey: 'other' } };
  settings = { enabled: true, goldEnabled: true, ceraEnabled: true, mailEnabled: true,
    limits: { ceraPerGrant: 0, ceraPerDay: 0, tokenCeraPerGrant: 0, tokenCeraPerDay: 0, mailGoldPerMail: 0, mailsPerDay: 0 },
    itemPolicy: { equipment: false, material: true, consumable: true, quest: true, other: true, mall: false, overrides: [] }, revision: 3 };
  mocked.mockReset();
  mocked.mockImplementation(async (path, payload) => {
    if (path === 'auth/status') return { initialized: true };
    if (path === 'auth/session') return { id: 1, loginName: '管理员甲', permissions: ['QueryPlayers', 'SendMail', 'GrantCera', 'ViewAudit'], expiresAt: '2030-01-01T00:00:00Z' };
    if (path === 'player-portal/settings') {
      if (payload) { const saved = structuredClone(payload as PlayerPortalSettings); settings = { ...saved, revision: saved.revision + 1 }; }
      return structuredClone(settings);
    }
    if (path === 'player-portal/sessions') return [];
    if (path.startsWith('mail/items?')) return { items: searchRows(), page: 1, pageSize: 30, hasMore: false };
    if (path.startsWith('mail/items/')) {
      const id = Number(path.split('/').pop());
      if (!items[id]) throw new ApiError(400, '此物品不支持当前用途。');
      return { item: entry(id), kind: 'stackable', defaultSealed: false, durability: 0, equipment: null, stackLimit: 1000, groupKey: items[id].groupKey };
    }
    return undefined;
  });
});
const saved = () => mocked.mock.calls.filter(([path, payload]) => path === 'player-portal/settings' && payload)
  .map(([, payload]) => (payload as PlayerPortalSettings).itemPolicy.overrides);
const rule = (itemId: number, allowed = true, maxPerMail: number | null = null): PlayerItemRule => ({ itemId, allowed, maxPerMail });
async function open(overrides: PlayerItemRule[] = []) {
  settings.itemPolicy.overrides = overrides;
  renderApp('/player-portal');
  await screen.findByLabelText('物品搜索');
}
const rows = () => [...document.querySelectorAll<HTMLElement>('.rule-row')];
async function search() { fireEvent.change(screen.getByLabelText('物品搜索'), { target: { value: '完成券' } }); return screen.findByRole('button', { name: '允许物品 3' }); }

describe('单物品规则的同名分组', () => {
  // 添加、改上限、移除三个用例用同一组候选（3、4、5）和同一条旁观规则（9），核对作用的编号一致。
  it('从搜索添加作用于整组编号，其他规则不变', async () => {
    await open([rule(9, false, 7)]);
    fireEvent.click(await search());
    await waitFor(() => expect(saved()).toHaveLength(1));
    expect(saved()[0]).toEqual([rule(3), rule(4), rule(5), rule(9, false, 7)]);
    expect(await screen.findByText('（同名 3 件）')).toBeTruthy();
  });
  it('改上限作用于搜索添加的同一组编号，其他规则不变', async () => {
    await open([rule(3), rule(4), rule(5), rule(9, false, 7)]);
    expect(await screen.findByText('（同名 3 件）')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('单次上限 3'), { target: { value: '25' } });
    await waitFor(() => expect(saved()).toHaveLength(1));
    expect(saved()[0]).toEqual([rule(3, true, 25), rule(4, true, 25), rule(5, true, 25), rule(9, false, 7)]);
  });
  it('移除作用于搜索添加的同一组编号，其他规则不变', async () => {
    await open([rule(3), rule(4), rule(5), rule(9, false, 7)]);
    expect(await screen.findByText('（同名 3 件）')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: '移除物品规则 3' }));
    await waitFor(() => expect(saved()).toHaveLength(1));
    expect(saved()[0]).toEqual([rule(9, false, 7)]);
  });
  it('编辑已有规则只改已配置的成员，未配置的同名编号不加入', async () => {
    await open([rule(3), rule(5)]);
    expect(await screen.findByText('（同名 2 件）')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('单次上限 3'), { target: { value: '25' } });
    await waitFor(() => expect(saved()).toHaveLength(1));
    expect(saved()[0]).toEqual([rule(3, true, 25), rule(5, true, 25)]);
  });
  it('混合状态保留：改上限不动逐件的允许与禁止，搜索添加不动逐件的上限', async () => {
    await open([rule(3, true, 5), rule(4, false, 10)]);
    expect(await screen.findByText('（同名 2 件）')).toBeTruthy();
    expect(within(rows()[0]).getByText('混合')).toBeTruthy();
    const allow = await search();
    expect(screen.getByText('部分覆盖')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('单次上限 3'), { target: { value: '25' } });
    await waitFor(() => expect(saved()).toHaveLength(1));
    expect(saved()[0]).toEqual([rule(3, true, 25), rule(4, false, 25)]);
    await waitFor(() => expect((allow as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(allow);
    await waitFor(() => expect(saved()).toHaveLength(2));
    expect(saved()[1]).toEqual([rule(3, true, 25), rule(4, true, 25), rule(5)]);
  });
  it('职业集合相同即使顺序不同也合并；职业不同或没有职业信息的同名物品各自成行', async () => {
    const name = '白金徽章 [闪电之舞]';
    items = { 11: { name, jobs: ['格斗家（女）', '格斗家（男）'], groupKey: 'both' }, 12: { name, jobs: ['格斗家（男）', '格斗家（女）'], groupKey: 'both' },
      13: { name, jobs: ['格斗家（男）'], groupKey: 'male' }, 14: { name, groupKey: 'none' } };
    await open([rule(11), rule(12), rule(13), rule(14)]);
    expect(await screen.findByText('（同名 2 件）')).toBeTruthy();
    await waitFor(() => expect(rows()).toHaveLength(3));
    expect(screen.getByText('（格斗家（女）、格斗家（男））')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: '移除物品规则 11' }));
    await waitFor(() => expect(saved()).toHaveLength(1));
    expect(saved()[0]).toEqual([rule(13), rule(14)]);
  });
  it('服务端新增同名区分条件时，页面不需要知道条件本身，添加与展示都跟随服务端的分组', async () => {
    // 名称与职业完全相同，只有分组键不同，相当于服务端多了一种区分条件。
    items = { 3: ticket, 4: ticket, 5: { ...ticket, groupKey: 'ticket-variant' } };
    await open([rule(3, true, 9), rule(5, false)]);
    await waitFor(() => expect(rows()).toHaveLength(2));
    fireEvent.click(await search());
    await waitFor(() => expect(saved()).toHaveLength(1));
    expect(saved()[0]).toEqual([rule(3, true, 9), rule(4), rule(5, false)]);
    expect(await screen.findByText('（同名 2 件）')).toBeTruthy();
    expect(rows()).toHaveLength(2);
  });
  it('读不到详情的物品单独成行', async () => {
    await open([rule(3), rule(4), rule(777), rule(778)]);
    expect(await screen.findByText('（同名 2 件）')).toBeTruthy();
    expect(rows()).toHaveLength(3);
    fireEvent.click(screen.getByRole('button', { name: '移除物品规则 778' }));
    await waitFor(() => expect(saved()).toHaveLength(1));
    expect(saved()[0]).toEqual([rule(3), rule(4), rule(777)]);
  });
});
