import React, { useEffect, useMemo, useState } from 'react';
import { VinaExportBar } from './VinaExportBar.jsx';

export function VinaDataGrid({
  columns = [],
  rows = [],
  rowKey = (row, idx) => row?.id ?? row?.code ?? idx,
  searchPlaceholder = 'Tìm kiếm theo mã, tên, số điện thoại...',
  defaultPageSize = 15,
  pageSizeOptions = [15, 25, 50],
  onExportExcel,
  onExportPdf,
  onExportXml,
  excelUrl,
  pdfUrl,
  xmlUrl,
  filterSlot = null,
  toolbarExtra = null,
  onRowDoubleClick = null,
  onRowClick = null,
  emptyText = 'Không có bản ghi phù hợp.'
}) {
  const [search, setSearch] = useState('');
  const [pageSize, setPageSize] = useState(defaultPageSize);
  const [page, setPage] = useState(1);

  const filteredRows = useMemo(() => {
    const q = search.trim().toLowerCase();
    if (!q) return rows;
    return rows.filter((row) =>
      columns.some((col) => {
        const raw = typeof col.accessor === 'function' ? col.accessor(row) : row?.[col.key];
        return raw !== null && raw !== undefined && String(raw).toLowerCase().includes(q);
      })
    );
  }, [rows, columns, search]);

  const totalPages = Math.max(1, Math.ceil(filteredRows.length / pageSize));
  const safePage = Math.min(page, totalPages);

  useEffect(() => {
    setPage(1);
  }, [search, pageSize, rows.length]);

  const pageRows = useMemo(() => {
    const start = (safePage - 1) * pageSize;
    return filteredRows.slice(start, start + pageSize);
  }, [filteredRows, safePage, pageSize]);

  return (
    <div className="vc-datagrid">
      <div className="vc-datagrid-toolbar">
        <div className="vc-datagrid-filters">
          <input
            type="search"
            className="vc-input vc-search-input"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder={searchPlaceholder}
            aria-label="Tìm kiếm bảng dữ liệu"
          />
          {filterSlot}
        </div>
        <VinaExportBar
          onExportExcel={onExportExcel}
          onExportPdf={onExportPdf}
          onExportXml={onExportXml}
          excelUrl={excelUrl}
          pdfUrl={pdfUrl}
          xmlUrl={xmlUrl}
          extraActions={toolbarExtra}
        />
      </div>

      <div className="vc-table-wrap table-wrap">
        <table className="vc-table">
          <thead>
            <tr>
              {columns.map((col) => (
                <th
                  key={col.key ?? col.header}
                  className={col.numeric ? 'vc-cell-num' : undefined}
                >
                  {col.header}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {pageRows.length === 0 ? (
              <tr>
                <td colSpan={Math.max(1, columns.length)} style={{ textAlign: 'center', padding: '24px', color: '#64748b' }}>
                  {emptyText}
                </td>
              </tr>
            ) : (
              pageRows.map((row, idx) => (
                <tr
                  key={rowKey(row, idx)}
                  onClick={onRowClick ? () => onRowClick(row) : undefined}
                  onDoubleClick={onRowDoubleClick ? () => onRowDoubleClick(row) : undefined}
                  style={onRowDoubleClick || onRowClick ? { cursor: 'pointer' } : undefined}
                  title={onRowDoubleClick ? 'Nhấp đúp để mở chi tiết' : undefined}
                >
                  {columns.map((col) => {
                    const raw = typeof col.accessor === 'function' ? col.accessor(row) : row?.[col.key];
                    const rendered = col.render ? col.render(raw, row) : (raw ?? '—');
                    const cls = [
                      col.numeric ? 'vc-cell-num' : '',
                      col.nowrap ? 'vc-cell-nowrap' : ''
                    ]
                      .filter(Boolean)
                      .join(' ');
                    return (
                      <td key={col.key ?? col.header} className={cls || undefined}>
                        {rendered}
                      </td>
                    );
                  })}
                </tr>
              ))
            )}
          </tbody>
        </table>
      </div>

      <div className="vc-pagination">
        <div>
          Trang <strong>{safePage}</strong> / <strong>{totalPages}</strong> · Tổng{' '}
          <strong>{filteredRows.length}</strong> bản ghi
        </div>
        <div className="vc-pagination-controls">
          <label style={{ display: 'inline-flex', alignItems: 'center', gap: '6px' }}>
            <span>Hiển thị</span>
            <select
              className="vc-select"
              value={pageSize}
              onChange={(e) => setPageSize(Number(e.target.value))}
              aria-label="Số dòng mỗi trang"
            >
              {pageSizeOptions.map((sz) => (
                <option key={sz} value={sz}>
                  {sz} dòng
                </option>
              ))}
            </select>
          </label>
          <button
            type="button"
            className="vc-btn"
            onClick={() => setPage((p) => Math.max(1, p - 1))}
            disabled={safePage <= 1}
          >
            Trước
          </button>
          <button
            type="button"
            className="vc-btn"
            onClick={() => setPage((p) => Math.min(totalPages, p + 1))}
            disabled={safePage >= totalPages}
          >
            Sau
          </button>
        </div>
      </div>
    </div>
  );
}
