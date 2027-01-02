import com.android.aapt.Resources.XmlNode;
import com.android.tools.build.bundletool.model.utils.xmlproto.XmlProtoNode;
import com.android.tools.build.bundletool.xml.XmlProtoToXmlConverter;
import javax.xml.transform.TransformerFactory;
import javax.xml.transform.dom.DOMSource;
import javax.xml.transform.stream.StreamResult;

// bundletool dump decodes the manifest but not XML resources in an AAB.
class BundleXml {
    public static void main(String[] args) throws Exception {
        var document = XmlProtoToXmlConverter.convert(new XmlProtoNode(XmlNode.parseFrom(System.in)));
        TransformerFactory.newInstance().newTransformer().transform(new DOMSource(document), new StreamResult(System.out));
    }
}
