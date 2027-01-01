using System;
using System.Drawing;
using System.Windows.Forms;

// Keep the native selection, keyboard navigation and assistive technology
// support. Only the cell spacing, selection ink and column headings differ.
internal sealed class DetailTable : ListView
{
    readonly ImageList spacing;
    int P(int dip) { return Theme.Px(this,dip); }
    public DetailTable(Control owner,string label)
    {
        AccessibleName=label;
        Font=Theme.Face(owner,9.5f);
        FullRowSelect=true;
        HideSelection=false;
        ShowItemToolTips=true;
        MultiSelect=false;
        View=View.Details;
        BorderStyle=BorderStyle.None;
        HeaderStyle=ColumnHeaderStyle.Nonclickable;
        ForeColor=Theme.Ink;
        BackColor=Theme.Surface;
        DoubleBuffered=true;
        OwnerDraw=true;
        HandleCreated+=delegate { Theme.Native(this,true); };
        spacing=new ImageList { ImageSize=new Size(1,Math.Min(256,Theme.Px(owner,29))) };
        SmallImageList=spacing;
    }
    internal void RescaleRows(float ratio)
    {
        Font=Theme.Face(this,9.5f);
        spacing.ImageSize=new Size(1,Math.Min(256,P(29)));
        foreach(ColumnHeader column in Columns) column.Width=(int)Math.Round(column.Width*ratio);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && spacing!=null) { SmallImageList=null; spacing.Dispose(); }
        base.Dispose(disposing);
    }
    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        using (var back=new SolidBrush(Theme.SurfaceHi)) e.Graphics.FillRectangle(back,e.Bounds);
        using (var line=new Pen(Theme.Border))
            e.Graphics.DrawLine(line,e.Bounds.Left,e.Bounds.Bottom-1,e.Bounds.Right,e.Bounds.Bottom-1);
        Theme.Draw(e.Graphics,e.Header.Text,Theme.Face(this,9f,FontStyle.Bold),Rectangle.Inflate(e.Bounds,-P(10),0),Theme.Muted,TextFormatFlags.Left);
    }
    protected override void OnDrawItem(DrawListViewItemEventArgs e) { }
    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        var box=e.Bounds;
        if (e.ColumnIndex==0) box.Width=Columns[0].Width;
        using (var back=new SolidBrush(e.Item.Selected ? Theme.AccentSoft : Theme.Surface))
            e.Graphics.FillRectangle(back,box);
        if (e.Item.Selected && e.ColumnIndex==0)
            using (var brush=new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(brush,box.Left,box.Top,P(3),box.Height);
        if (box.Width>P(20)) Theme.Draw(e.Graphics,e.SubItem.Text,Font,Rectangle.Inflate(box,-P(10),0),
            e.Item.Selected ? Theme.Accent : e.SubItem.ForeColor,TextFormatFlags.Left);
    }
}
