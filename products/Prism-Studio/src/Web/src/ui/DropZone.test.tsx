import { act, fireEvent, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { expectAccessible } from '@/test/a11y';
import { renderUi } from '@/test/render';
import { DropZone } from './DropZone';

function transfer(files: File[]) {
  return {
    types: ['Files'],
    files,
    items: files.map((f) => ({ kind: 'file', type: f.type })),
    dropEffect: 'none',
  };
}

const yaml = new File(['openapi: 3.1.0'], 'orders.yaml', { type: '' });
const image = new File(['x'], 'cat.png', { type: 'image/png' });

function zone(onFiles = vi.fn(), accept: string[] = ['.yaml', '.json']) {
  return renderUi(
    <DropZone accept={accept} maxBytes={1024} describe={(n) => `Drop to import ${n} file${n === 1 ? '' : 's'}`} onFiles={onFiles} browseLabel="Choose a file to import" />,
  );
}

describe('DropZone', () => {
  it('appears only while files are dragged over the window, saying what will happen', async () => {
    const onFiles = vi.fn();
    zone(onFiles);
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
    act(() => { fireEvent.dragEnter(window, { dataTransfer: transfer([yaml]) }); });
    const region = screen.getByRole('region', { name: 'Drop to import 1 file' });
    await expectAccessible();
    fireEvent.dragOver(region, { dataTransfer: transfer([yaml]) });
    expect(region).toHaveAttribute('data-drop-state', 'over');
    fireEvent.drop(region, { dataTransfer: transfer([yaml]) });
    expect(onFiles).toHaveBeenCalledWith([yaml]);
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
  });

  it('refuses a wrong type before release', () => {
    zone(vi.fn(), ['application/json']);
    act(() => { fireEvent.dragEnter(window, { dataTransfer: transfer([image]) }); });
    const region = screen.getByRole('region');
    fireEvent.dragOver(region, { dataTransfer: transfer([image]) });
    expect(region).toHaveAttribute('data-drop-state', 'refused');
    expect(region).toHaveTextContent("Can't drop here");
  });

  it('refuses on drop what only the name can tell, and a file too large', () => {
    const onFiles = vi.fn();
    zone(onFiles);
    act(() => { fireEvent.dragEnter(window, { dataTransfer: transfer([image]) }); });
    fireEvent.drop(screen.getByRole('region'), { dataTransfer: transfer([image]) });
    expect(screen.getByRole('alert')).toHaveTextContent("cat.png isn't a file this accepts (.yaml, .json).");
    const big = new File(['x'.repeat(2048)], 'big.json', { type: 'application/json' });
    act(() => { fireEvent.dragEnter(window, { dataTransfer: transfer([big]) }); });
    fireEvent.drop(screen.getByRole('region'), { dataTransfer: transfer([big]) });
    expect(screen.getByRole('alert')).toHaveTextContent('big.json is larger than');
    expect(onFiles).not.toHaveBeenCalled();
  });

  it('always offers Browse', async () => {
    const onFiles = vi.fn();
    const { user, container } = zone(onFiles);
    expect(screen.getByRole('button', { name: 'Choose a file to import' })).toBeInTheDocument();
    await user.upload(container.querySelector('input[type=file]') as HTMLInputElement, yaml);
    expect(onFiles).toHaveBeenCalledWith([yaml]);
  });
});
