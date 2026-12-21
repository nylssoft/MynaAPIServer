# Markdown example

This page demonstrates Markdown formatting and shows how to configure pages served by MynaAPIServer.

## Formatting

Use Markdown for **bold** and *emphasized* text, lists, links, and images. The API converts Markdown to HTML; the client controls how that HTML is displayed.

- [Open this example in the portal](/desktop/?page=example)
- [MynaAPIServer documentation](https://github.com/nylssoft/MynaAPIServer)

### Image

![Sample landscape](/images/sample/heimgartengrat.jpg)

The image is a separate file, not an attachment in this Markdown page. Its source is `APIServer/wwwroot/images/sample/heimgartengrat.jpg`. The publish profile excludes sample images, so deploy this file to `wwwroot/images/sample/` or replace the URL with an image hosted by your deployment. If you use a reverse proxy, route `/images/sample/` to the API. The portal link assumes TsMynaPortal is available at `/desktop/` on the same origin.

## Configure pages

This excerpt shows the `Markdown` setting in `appsettings.json`. Content paths are relative to the server's working directory.

```json
{
  "Markdown": [
    { "Id": "copyright", "Content": "sampledata/Copyright.md" },
    { "Id": "example", "Content": "sampledata/Example.md" },
    {
      "Id": "legal",
      "Content": "sampledata/Legal.md",
      "Languages": [
        { "Language": "de", "Content": "sampledata/Legal-de.md" }
      ]
    },
    {
      "Id": "cookies",
      "Content": "sampledata/Cookies.md",
      "Languages": [
        { "Language": "de", "Content": "sampledata/Cookies-de.md" }
      ]
    }
  ]
}
```

Request `/api/pwdman/markdown/cookies?locale=de-DE` to retrieve the German cookie notice. To open the cookie notice in the portal, use `/desktop/?page=cookies`. The portal uses the language selected by the user. The API returns the rendered HTML as a JSON string.

Instead of a file path, `Content` can be a numeric Markdown document ID. Configure sharing permissions before making a document available. Access restrictions apply to the entire page or document, not to individual sections. For file-backed pages, set the configuration's `Role`; for stored documents, set the document's access role. Keep private content out of publicly accessible pages.

## Slideshow photos

`PwdMan:SlideShowPublicPhotos` and `PwdMan:SlideShowFamilyPhotos` point to JSON photo lists. The slideshow client is hosted separately, so make sure its image URLs are accessible to that client.

For deployment, security, and email configuration, see the [server README](https://github.com/nylssoft/MynaAPIServer#readme). Never include secrets in Markdown pages or committed configuration.
