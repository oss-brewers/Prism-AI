// The header's menus (design 12, section 4.1): help, and the account with its choices. A chunk of their own, so that Fluent's menu stays out
// of the shell's entry (L10, section 13); AppShell fetches it as soon as the shell is up.
import {
  Button, makeStyles, Menu, MenuDivider, MenuGroup, MenuGroupHeader, MenuItem, MenuItemRadio, MenuList, MenuPopover, MenuTrigger, tokens, Tooltip,
  type MenuProps,
} from '@fluentui/react-components';
import { QuestionCircleRegular } from '@fluentui/react-icons';
import type { ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import { initialsOf, type AccountMenu } from './AppShell';
import { afterMenuCloses } from './afterMenuCloses';
import type { MenuAction } from './Menus';
import { formatShortcut } from './shortcuts';

const useStyles = makeStyles({
  initials: {
    display: 'inline-grid', placeItems: 'center', width: '28px', height: '28px', borderRadius: tokens.borderRadiusCircular,
    backgroundColor: tokens.colorBrandBackground, color: tokens.colorNeutralForegroundOnBrand, fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold, '::before': { content: 'attr(data-initials)' },
  },
});

interface Opening { open: boolean; onOpenChange: (open: boolean) => void }

export function HelpMenu({ help, open, onOpenChange }: { help: readonly MenuAction[] } & Opening) {
  const { t } = useTranslation();
  return (
    <Menu open={open} onOpenChange={(_, d) => onOpenChange(d.open)}>
      <MenuTrigger disableButtonEnhancement>
        <Tooltip content={t('shell.help')} relationship="label">
          <Button appearance="subtle" icon={<QuestionCircleRegular />} />
        </Tooltip>
      </MenuTrigger>
      <MenuPopover>
        <MenuList>
          {help.map((a) => <MenuItem key={a.id} onClick={afterMenuCloses(a.onSelect)} secondaryContent={a.shortcut === undefined ? null : formatShortcut(a.shortcut)}>{a.label}</MenuItem>)}
        </MenuList>
      </MenuPopover>
    </Menu>
  );
}

export function AccountButton({ account, open, onOpenChange }: { account: AccountMenu } & Opening) {
  const { t } = useTranslation();
  const styles = useStyles();
  const checked: MenuProps['checkedValues'] = Object.fromEntries((account.choices ?? []).map((c) => [c.name, [c.value]]));
  return (
    <Menu open={open} onOpenChange={(_, d) => onOpenChange(d.open)} checkedValues={checked}
      onCheckedValueChange={(_, d) => account.choices?.find((c) => c.name === d.name)?.onChange(d.checkedItems[0] ?? '')}>
      <MenuTrigger disableButtonEnhancement>
        <Tooltip content={t('shell.account', { name: account.name })} relationship="label">
          <Button appearance="subtle" shape="circular" icon={<span className={styles.initials} data-initials={initialsOf(account.name)} aria-hidden />} />
        </Tooltip>
      </MenuTrigger>
      <MenuPopover>
        <MenuList>
          {account.sections.map((section, i) => (
            <MenuGroup key={section.label ?? i}>
              {i > 0 && <MenuDivider />}
              {section.label !== undefined && <MenuGroupHeader>{section.label}</MenuGroupHeader>}
              {section.actions.map((a) => <MenuItem key={a.id} icon={(a.icon as ReactElement | undefined) ?? null} onClick={afterMenuCloses(a.onSelect)} disabled={a.disabled ?? false}>{a.label}</MenuItem>)}
            </MenuGroup>
          ))}
          {(account.choices ?? []).map((c) => (
            <MenuGroup key={c.name}>
              <MenuDivider />
              <MenuGroupHeader>{c.label}</MenuGroupHeader>
              {c.options.map((o) => <MenuItemRadio key={o.value} name={c.name} value={o.value}>{o.label}</MenuItemRadio>)}
            </MenuGroup>
          ))}
        </MenuList>
      </MenuPopover>
    </Menu>
  );
}
